using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using ZunClip.Core.Config;
using ZunClip.Core.Infrastructure;

namespace ZunClip.Core.Games;

/// <summary>Jeu détecté (ou application au premier plan).</summary>
public sealed record GameInfo(string Name, string ExeName, string? ExePath, uint ProcessId, IntPtr Window, bool IsKnownGame, bool IsFullscreen,
    string Source = "", string? Icon = null)
{
    /// <summary>Nom utilisable dans un nom de fichier.</summary>
    public string SafeName => ClipNaming.Sanitize(Name);
}

/// <summary>
/// Détection automatique du jeu au premier plan, en combinant (du plus sûr au plus large) :
///  1. vos jeux ajoutés à la main ;
///  2. les jeux installés dans les launchers (Steam, Epic, GOG, EA, Ubisoft, Battle.net, Riot, Rockstar, Amazon, Xbox, itch.io)
///     et la liste de jeux de Windows ;
///  3. la liste intégrée de ZunClip et la base des jeux détectables de Discord ;
///  4. le moteur de jeu (Unity, Unreal, Godot, GameMaker, RPG Maker, Ren'Py, LÖVE, MonoGame…) ;
///  5. le comportement : plein écran / sans bordure, Direct3D, Vulkan ou OpenGL chargé, charge du GPU.
/// Une liste noire écarte navigateurs, lecteurs, logiciels de montage, de 3D et de développement.
/// Aucun accès à la mémoire des jeux, aucune injection : compatible avec les anti-cheats.
/// </summary>
public sealed class GameDetector : IDisposable
{
    private static readonly Lazy<Dictionary<string, string>> KnownGames = new(LoadKnownGames);

    /// <summary>Exécutables qui ne sont jamais des jeux, même en plein écran ou dans un dossier de jeu.</summary>
    private static readonly HashSet<string> NeverGames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Navigateurs
        "explorer.exe", "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "opera_gx.exe", "brave.exe", "vivaldi.exe", "arc.exe", "zen.exe", "librewolf.exe",
        // Lecteurs, musique
        "vlc.exe", "mpc-hc64.exe", "mpc-be64.exe", "mpv.exe", "potplayermini64.exe", "wmplayer.exe", "Video.UI.exe", "Microsoft.Media.Player.exe", "spotify.exe",
        "Music.UI.exe", "foobar2000.exe", "AIMP.exe", "Plex.exe", "Netflix.exe", "kodi.exe", "stremio.exe",
        // Discussion, launchers, outils de capture
        "discord.exe", "discordcanary.exe", "discordptb.exe", "Teams.exe", "ms-teams.exe", "zoom.exe", "slack.exe", "WhatsApp.exe", "Telegram.exe", "Signal.exe",
        "steam.exe", "steamwebhelper.exe", "EpicGamesLauncher.exe", "EpicWebHelper.exe", "GalaxyClient.exe", "EADesktop.exe", "upc.exe", "UbisoftConnect.exe",
        "Battle.net.exe", "RiotClientServices.exe", "RiotClientUx.exe", "LeagueClient.exe", "LeagueClientUx.exe", "Launcher.exe", "RockstarLauncher.exe",
        "itch.exe", "Playnite.DesktopApp.exe", "Playnite.FullscreenApp.exe", "XboxPcApp.exe", "GameBar.exe",
        "obs64.exe", "obs32.exe", "Medal.exe", "ShareX.exe", "NVIDIA App.exe", "NVIDIA Share.exe", "SteelSeriesGG.exe", "SteelSeriesEngine.exe",
        "ZunClip.exe", "zunclip-cli.exe", "wallpaper32.exe", "wallpaper64.exe", "webwallpaper32.exe", "LosslessScaling.exe", "Lossless Scaling.exe",
        "vrmonitor.exe", "vrserver.exe", "vrcompositor.exe", "vrwebhelper.exe", "vrdashboard.exe", "OculusClient.exe",
        // Montage, image, 3D
        "Adobe Premiere Pro.exe", "AfterFX.exe", "Photoshop.exe", "Illustrator.exe", "Resolve.exe", "vegas200.exe", "vegas210.exe", "vegas220.exe", "CapCut.exe",
        "Shotcut.exe", "kdenlive.exe", "Audacity.exe", "FL64.exe", "Ableton Live 12 Suite.exe", "blender.exe", "3dsmax.exe", "maya.exe", "Cinema 4D.exe",
        "houdini.exe", "ZBrush.exe", "SubstancePainter.exe", "Adobe Substance 3D Painter.exe", "krita.exe", "gimp-2.10.exe", "gimp-3.0.exe", "paintdotnet.exe",
        "Figma.exe", "Clip Studio Paint.exe", "CLIPStudioPaint.exe",
        // Développement, éditeurs de jeux
        "devenv.exe", "Code.exe", "Cursor.exe", "rider64.exe", "idea64.exe", "pycharm64.exe", "WindowsTerminal.exe", "Unity.exe", "Unity Hub.exe",
        "UnrealEditor.exe", "UE4Editor.exe", "RobloxStudioBeta.exe", "RobloxStudio.exe", "GameMaker.exe", "GameMakerStudio.exe", "RPGMZ.exe", "RPGMV.exe",
        // Bureautique, système
        "ApplicationFrameHost.exe", "SearchHost.exe", "StartMenuExperienceHost.exe", "ShellExperienceHost.exe", "LockApp.exe", "Taskmgr.exe",
        "powerpnt.exe", "winword.exe", "excel.exe", "outlook.exe", "notepad.exe", "Notion.exe", "Obsidian.exe", "Claude.exe", "ChatGPT.exe",
    };

    private readonly Func<GamesConfig> _cfg;
    private readonly Dictionary<string, string> _nameCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Verdict> _verdicts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<uint, byte> _probing = new();
    private Timer? _discordTimer;
    private bool _online;

    /// <summary>Décision mise en cache pour un processus (PID + chemin) : jeu ou non, nom, origine.</summary>
    private sealed record Verdict(bool IsGame, string? Name, string Source, string? Icon, bool Pending = false);

    public GameLibraries Libraries { get; } = new();
    public DiscordGameDb Discord { get; } = new();
    public ForegroundWatcher? Foreground_ { get; private set; }

    /// <summary>La fenêtre au premier plan a changé (signalé par Windows, sans scan en boucle).</summary>
    public event Action? ForegroundChanged;

    public GameDetector(Func<GamesConfig> cfg) { _cfg = cfg; }

    /// <summary>
    /// Lance la lecture des launchers, le chargement de la base Discord (copie locale) et sa mise à jour hebdomadaire
    /// si <paramref name="online"/>, ainsi que le suivi de la fenêtre active.
    /// </summary>
    public void Start(bool online)
    {
        _online = online;
        Libraries.Changed += ClearCache;
        Discord.Changed += ClearCache;
        Task.Run(() =>
        {
            try { Discord.LoadCache(); } catch { }
            try { Libraries.Start(); } catch (Exception ex) { Log.Warn("Lecture des launchers", ex); }
            ClearCache();
        });
        _discordTimer = new Timer(_ => RefreshDiscordIfDue(), null, TimeSpan.FromSeconds(30), TimeSpan.FromHours(12));
        Foreground_ = new ForegroundWatcher();
        Foreground_.Changed += _ => ForegroundChanged?.Invoke();
    }

    private void RefreshDiscordIfDue()
    {
        if (_online && _cfg().UseDiscordList && Discord.NeedsRefresh) _ = Discord.RefreshAsync();
    }

    public void ClearCache() => _verdicts.Clear();

    public static IReadOnlyDictionary<string, string> KnownGameList => KnownGames.Value;

    /// <summary>Jeu actuellement au premier plan, ou null si l'application au premier plan n'est pas un jeu.</summary>
    public GameInfo? DetectForeground() => Inspect(Native.GetForegroundWindow(), requireGame: true);

    /// <summary>Application au premier plan (jeu ou non) — sert au nommage des clips.</summary>
    public GameInfo? Foreground() => Inspect(Native.GetForegroundWindow(), requireGame: false);

    public GameInfo? Inspect(IntPtr hwnd, bool requireGame)
    {
        if (hwnd == IntPtr.Zero) return null;
        hwnd = Native.GetAncestor(hwnd, Native.GA_ROOTOWNER);
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == Environment.ProcessId) return null;
        var path = Native.GetProcessPath(pid);
        var exe = path != null ? Path.GetFileName(path) : null;
        if (exe == null || path == null) return null;
        var cfg = _cfg();
        bool excluded = cfg.Excluded.Any(e => string.Equals(e, exe, StringComparison.OrdinalIgnoreCase));
        if (excluded && requireGame) return null;

        bool fullscreen = IsFullscreen(hwnd);
        var v = excluded ? new Verdict(false, null, "Exclu", null) : Classify(pid, path, exe, hwnd, fullscreen, cfg);
        bool isGame = v.IsGame || (!excluded && fullscreen && cfg.AutoDetect && !IsNeverGame(exe, path));
        if (requireGame && !isGame) return null;
        string name = v.Name ?? TitleName(hwnd) ?? FriendlyName(exe, path);
        string source = v.IsGame ? v.Source : isGame ? "Plein écran" : "";
        return new GameInfo(name, exe, path, pid, hwnd, isGame, fullscreen, source, v.Icon);
    }

    private static bool IsNeverGame(string exe, string path) =>
        NeverGames.Contains(exe) || path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase);

    private Verdict Classify(uint pid, string path, string exe, IntPtr hwnd, bool fullscreen, GamesConfig cfg)
    {
        var custom = cfg.CustomGames.FirstOrDefault(g => string.Equals(g.Exe, exe, StringComparison.OrdinalIgnoreCase));
        if (custom != null) return new Verdict(true, custom.Name, "Ajouté par vous", Libraries.Find(path)?.Icon);
        string key = pid + "|" + path;
        if (_verdicts.TryGetValue(key, out var cached) && !cached.Pending) return cached;
        var v = Decide(pid, path, exe, hwnd, fullscreen, cfg);
        if (!v.Pending) _verdicts[key] = v;
        if (_verdicts.Count > 500) _verdicts.Clear();
        return v;
    }

    private Verdict Decide(uint pid, string path, string exe, IntPtr hwnd, bool fullscreen, GamesConfig cfg)
    {
        if (IsNeverGame(exe, path)) return new Verdict(false, null, "", null);
        // Outils livrés avec les jeux (rapport de plantage, lanceur, installation…) : pas des jeux
        if (HelperExeParts.Any(exe.ToLowerInvariant().Contains) && !KnownGames.Value.ContainsKey(exe)) return new Verdict(false, null, "", null);
        var lib = Libraries.Find(path);
        string? libName = lib == null || lib.Launcher == "Windows" || string.IsNullOrEmpty(lib.Name) ? null : lib.Name;
        string? known = KnownGames.Value.TryGetValue(exe, out var kn) ? kn : null;
        string? discord = Discord.Find(path);
        // L'exécutable exact (liste de ZunClip) est plus précis qu'un dossier de launcher partagé (Riot : League / TFT)
        string? name = known ?? libName ?? discord;

        if (lib != null) return new Verdict(true, name, lib.Launcher, lib.Icon);
        if (known != null) return new Verdict(true, name, "Liste de ZunClip", null);
        if (discord != null) return new Verdict(true, name, "Base Discord", null);
        if (exe.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase) && Native.GetWindowTitle(hwnd).StartsWith("Minecraft", StringComparison.OrdinalIgnoreCase))
            return new Verdict(true, "Minecraft", "Minecraft Java", null);
        if (!cfg.AutoDetect) return new Verdict(false, null, "", null);

        var folderName = GameFromLibraryFolder(exe, path);
        if (folderName != null) return new Verdict(true, folderName, "Dossier de jeux", null);
        var engine = GameSignals.Engine(path);
        if (engine != null) return new Verdict(true, null, engine, null);

        // Comportement : seulement pour une grande fenêtre, analysé en arrière-plan (mesure du GPU ~1 s)
        if (!fullscreen && !CoversMostOfScreen(hwnd)) return new Verdict(false, null, "", null);
        if (_probing.TryAdd(pid, 0))
        {
            string key = pid + "|" + path;
            Task.Run(() =>
            {
                try
                {
                    bool gfx = GameSignals.UsesGraphicsApi(pid);
                    double gpu = gfx ? GameSignals.Gpu3DPercent(pid) : 0;
                    bool game = gfx && (gpu >= 20 || fullscreen && gpu >= 3);
                    _verdicts[key] = new Verdict(game, null, game ? $"Comportement (GPU {gpu:0} %)" : "", null);
                    if (game) { Log.Info($"Jeu détecté par son comportement : {exe} (GPU 3D {gpu:0} %)"); ForegroundChanged?.Invoke(); }
                }
                catch (Exception ex) { Log.Debug($"Analyse de {exe} : {ex.Message}"); }
                finally { _probing.TryRemove(pid, out _); }
            });
        }
        return new Verdict(false, null, "", null, Pending: true);
    }

    private static bool CoversMostOfScreen(IntPtr hwnd)
    {
        if (!Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd)) return false;
        Native.GetWindowRect(hwnd, out var r);
        var mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFOEX>() };
        if (!Native.GetMonitorInfoW(mon, ref mi)) return false;
        long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
        long screen = (long)(mi.rcMonitor.Right - mi.rcMonitor.Left) * (mi.rcMonitor.Bottom - mi.rcMonitor.Top);
        return screen > 0 && area >= screen * 0.6;
    }

    /// <summary>Titre de la fenêtre s'il ressemble à un nom de jeu (court, sans chemin ni nom de fichier).</summary>
    private static string? TitleName(IntPtr hwnd)
    {
        var t = Native.GetWindowTitle(hwnd).Trim();
        if (t.Length is < 2 or > 48 || t.Contains('\\') || t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        return t;
    }

    /// <summary>Programme au premier plan avant l'ouverture du menu de ZunClip (pour « Ajouter ce jeu »).</summary>
    public ForegroundApp? LastForegroundApp => Foreground_?.LastApp;

    /// <summary>Nom proposé pour un programme : launcher, base Discord, titre de fenêtre, puis nom de l'exécutable.</summary>
    public string SuggestName(ForegroundApp app)
    {
        var lib = Libraries.Find(app.Path);
        if (lib != null && !string.IsNullOrEmpty(lib.Name)) return lib.Name;
        if (KnownGames.Value.TryGetValue(app.ExeName, out var kn)) return kn;
        var d = Discord.Find(app.Path);
        if (d != null) return d;
        var t = app.Title.Trim();
        if (t.Length is >= 2 and <= 48) return t;
        return FriendlyName(app.ExeName, app.Path);
    }

    /// <summary>Résumé pour l'écran « Jeux » : jeux trouvés par launcher, état de la base Discord.</summary>
    public object Summary() => new
    {
        launchers = Libraries.Games.GroupBy(g => g.Launcher).Select(g => new { launcher = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList(),
        installes = Libraries.Games.Where(g => g.Launcher != "Windows").Take(400).Select(g => new { name = g.Name, launcher = g.Launcher }).ToList(),
        dernierScan = Libraries.LastScan,
        discord = new { count = Discord.Count, updated = Discord.Updated, error = Discord.LastError },
        connus = KnownGames.Value.Count,
    };

    /// <summary>Dossiers où les boutiques installent leurs jeux : le dossier qui suit est celui du jeu.</summary>
    private static readonly string[] LibraryMarkers =
    {
        @"\steamapps\common\", @"\Epic Games\", @"\GOG Games\", @"\GOG Galaxy\Games\", @"\XboxGames\", @"\Riot Games\",
        @"\Ubisoft Game Launcher\games\", @"\EA Games\", @"\Origin Games\", @"\Rockstar Games\", @"\itch\apps\",
        @"\Amazon Games\Library\", @"\Battle.net Games\", @"\Heroic\Games\",
    };

    /// <summary>Dossiers de boutique qui ne sont pas des jeux (lanceurs, outils).</summary>
    private static readonly string[] LibraryNotGames =
    {
        "Launcher", "Riot Client", "Social Club", "Steamworks Shared", "SteamVR", "Wallpaper Engine", "DirectX", "EpicOnlineServices",
        "Rockstar Games Launcher", "Steam Controller Configs", "Lossless Scaling", "Soundpad",
    };

    /// <summary>Exécutables d'outils fournis avec les jeux (rapport de plantage, installation, anti-triche…).</summary>
    private static readonly string[] HelperExeParts =
    {
        "crash", "report", "launcher", "setup", "install", "unins", "redist", "helper", "easyanticheat", "beservice", "battleye",
        "dxsetup", "vcredist", "cefprocess", "webhelper", "updater", "patcher", "bootstrap", "config", "settings",
    };

    /// <summary>
    /// Nom du jeu si l'exécutable vient d'une bibliothèque de jeux (Steam, Epic, GOG, Xbox, Riot, Ubisoft, EA, Rockstar…),
    /// même en mode fenêtré. Le nom est celui du dossier du jeu.
    /// </summary>
    public static string? GameFromLibraryFolder(string exe, string? path)
    {
        if (path == null || NeverGames.Contains(exe)) return null;
        var lower = exe.ToLowerInvariant();
        if (HelperExeParts.Any(lower.Contains)) return null;
        foreach (var marker in LibraryMarkers)
        {
            int i = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i < 0) continue;
            var rest = path[(i + marker.Length)..];
            int sep = rest.IndexOf('\\');
            if (sep <= 0) return null; // l'exe est directement dans le dossier de la boutique
            var folder = rest[..sep];
            if (LibraryNotGames.Any(n => folder.Equals(n, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(n + " ", StringComparison.OrdinalIgnoreCase))) return null;
            return folder.Replace('_', ' ').Trim();
        }
        return null;
    }

    /// <summary>Vrai si la fenêtre couvre entièrement son écran (plein écran exclusif ou sans bordure).</summary>
    public static bool IsFullscreen(IntPtr hwnd)
    {
        if (!Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd)) return false;
        if (hwnd == Native.GetShellWindow() || hwnd == Native.GetDesktopWindow()) return false;
        var cls = Native.GetWindowClass(hwnd);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
        Native.GetWindowRect(hwnd, out var r);
        var mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFOEX>() };
        if (!Native.GetMonitorInfoW(mon, ref mi)) return false;
        return r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
    }

    /// <summary>Nom lisible d'un exécutable : description du fichier, sinon nom du produit, sinon nom de l'exe.</summary>
    public string FriendlyName(string exe, string? path)
    {
        if (_nameCache.TryGetValue(exe, out var cached)) return cached;
        string name = Path.GetFileNameWithoutExtension(exe);
        try
        {
            if (path != null && File.Exists(path))
            {
                var vi = FileVersionInfo.GetVersionInfo(path);
                var candidate = !string.IsNullOrWhiteSpace(vi.ProductName) && vi.ProductName.Length <= 40 ? vi.ProductName : vi.FileDescription;
                if (!string.IsNullOrWhiteSpace(candidate) && !candidate.Contains("Unreal", StringComparison.OrdinalIgnoreCase)
                    && !candidate.Contains("Unity", StringComparison.OrdinalIgnoreCase) && candidate.Length <= 48)
                    name = candidate.Trim();
            }
        }
        catch { }
        // Suffixes techniques fréquents (« -Win64-Shipping »)
        foreach (var suffix in new[] { "-Win64-Shipping", "_x64", "-Win64", "Win64", "_DX12", "_dx11" })
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) name = name[..^suffix.Length];
        _nameCache[exe] = name;
        return name;
    }

    private static Dictionary<string, string> LoadKnownGames()
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ZunClip.Core.Games.known-games.json");
            if (s != null)
            {
                var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(s);
                if (entries != null) foreach (var kv in entries) dict[kv.Key] = kv.Value;
            }
        }
        catch (Exception ex) { Log.Warn("Liste des jeux connus illisible", ex); }
        return dict;
    }

    public void Dispose()
    {
        _discordTimer?.Dispose();
        Foreground_?.Dispose();
        Libraries.Dispose();
    }
}

/// <summary>Construction des noms de fichiers des clips.</summary>
public static class ClipNaming
{
    public static string Sanitize(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = s.Select(c => invalid.Contains(c) || c == '.' && false ? ' ' : c).ToArray();
        var clean = string.Join(" ", new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.');
        if (clean.Length > 60) clean = clean[..60].Trim();
        return string.IsNullOrEmpty(clean) ? "Bureau" : clean;
    }

    /// <summary>
    /// Applique le modèle de nom ({jeu}, {date}, {heure}, {duree}, {type}) et renvoie un chemin libre
    /// (ajoute « (2) », « (3) »… si le fichier existe déjà).
    /// </summary>
    public static string BuildPath(LibraryConfig lib, string game, DateTime when, string type, TimeSpan duration, string extension)
    {
        string safeGame = Sanitize(game);
        string name = lib.NamingPattern
            .Replace("{jeu}", safeGame, StringComparison.OrdinalIgnoreCase)
            .Replace("{date}", when.ToString("yyyy-MM-dd"), StringComparison.OrdinalIgnoreCase)
            .Replace("{heure}", when.ToString("HH-mm-ss"), StringComparison.OrdinalIgnoreCase)
            .Replace("{duree}", $"{(int)duration.TotalSeconds}s", StringComparison.OrdinalIgnoreCase)
            .Replace("{type}", type, StringComparison.OrdinalIgnoreCase);
        name = Sanitize(name.Replace('/', '-').Replace('\\', '-'));
        string dir = lib.FolderPerGame ? Path.Combine(lib.RootFolder, safeGame) : lib.RootFolder;
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name + extension);
        for (int i = 2; File.Exists(path) || File.Exists(Path.ChangeExtension(path, ".mp4")) || File.Exists(Path.ChangeExtension(path, ".mkv")); i++)
            path = Path.Combine(dir, $"{name} ({i}){extension}");
        return path;
    }
}
