using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ZunClip.Core.Infrastructure;
using Microsoft.Win32;

namespace ZunClip.Core.Games;

/// <summary>Jeu installé, trouvé dans un launcher (ou dans la liste de jeux de Windows).</summary>
public sealed record LibraryGame(string Name, string Launcher, string Folder, string? Exe = null, string? Icon = null, string? Cover = null, string? AppId = null);

/// <summary>
/// Lecture des jeux installés dans les launchers : Steam (toutes les bibliothèques, sur tous les disques), Epic Games,
/// GOG Galaxy, EA App, Ubisoft Connect, Battle.net, Riot, Rockstar, Amazon Games, Xbox / Microsoft Store, itch.io,
/// et la liste des jeux reconnus par Windows (GameConfigStore). Tout exécutable lancé depuis le dossier d'un de ces jeux
/// est un jeu. Lecture seule de fichiers et du registre : rien n'est envoyé, rien n'est injecté.
/// Les dossiers Steam et Epic sont surveillés : un jeu installé est pris en compte sans redémarrer.
/// </summary>
public sealed class GameLibraries : IDisposable
{
    private volatile IReadOnlyList<LibraryGame> _byFolder = Array.Empty<LibraryGame>();      // dossiers les plus longs d'abord
    private volatile IReadOnlyDictionary<string, LibraryGame> _byExe = new Dictionary<string, LibraryGame>();
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly object _gate = new();
    private Timer? _debounce;
    private Timer? _periodic;

    public IReadOnlyList<LibraryGame> Games { get; private set; } = Array.Empty<LibraryGame>();
    public DateTime LastScan { get; private set; }
    public event Action? Changed;

    /// <summary>Applications de launchers qui ne sont pas des jeux.</summary>
    private static readonly string[] NotGames =
    {
        "Steamworks Common Redistributables", "Steam Linux Runtime", "Proton", "SteamVR", "Wallpaper Engine", "Lossless Scaling",
        "Soundpad", "Steam Audio", "Source SDK", "Unreal Engine", "Epic Games Launcher", "EA app", "Battle.net", "Riot Client",
        "Rockstar Games Launcher", "Ubisoft Connect", "Amazon Games", "Social Club", "DirectX", "Redistributable", "Dedicated Server",
        "OVR Toolkit", "fpsVR", "VTube Studio", "Bongo Cat", "GameSave",
    };

    /// <summary>Noms de launcher à remplacer par le nom du jeu.</summary>
    private static readonly Dictionary<string, string> Renames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Minecraft Launcher"] = "Minecraft", ["Minecraft for Windows"] = "Minecraft",
    };

    /// <summary>Nom propre : sans ™ ® ©, et réparé s'il a été mal encodé dans le registre (« SPOREÔäó » → « SPORE »).</summary>
    public static string CleanName(string name)
    {
        if (name.IndexOfAny(new[] { 'Ã', 'Ô', 'â' }) >= 0)
        {
            foreach (int cp in new[] { 850, 437, 1252 })
                try
                {
                    var fixedName = Encoding.UTF8.GetString(Encoding.GetEncoding(cp).GetBytes(name));
                    if (!fixedName.Contains('�') && fixedName.Length < name.Length) { name = fixedName; break; }
                }
                catch { }
        }
        name = Regex.Replace(name.Replace("™", "").Replace("®", "").Replace("©", ""), @"\s{2,}", " ").Trim();
        return Renames.TryGetValue(name, out var r) ? r : name;
    }

    static GameLibraries() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public void Start()
    {
        Rescan();
        _periodic = new Timer(_ => Rescan(), null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
    }

    /// <summary>Jeu du launcher auquel appartient cet exécutable (chemin complet), ou null.</summary>
    public LibraryGame? Find(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return null;
        var path = Normalize(exePath);
        // Le dossier d'un launcher d'abord (nom officiel, icône) ; la liste de Windows ne donne que l'exécutable.
        foreach (var g in _byFolder)
            if (path.StartsWith(g.Folder, StringComparison.Ordinal)) return g;
        return _byExe.TryGetValue(path, out var exact) ? exact : null;
    }

    public void Rescan()
    {
        var found = new List<LibraryGame>();
        var steamDirs = new List<string>();
        void Try(string what, Action a) { try { a(); } catch (Exception ex) { Log.Debug($"Jeux {what} : {ex.Message}"); } }
        Try("Steam", () => found.AddRange(ScanSteam(steamDirs)));
        Try("Epic", () => found.AddRange(ScanEpic()));
        Try("GOG", () => found.AddRange(ScanGog()));
        Try("Ubisoft", () => found.AddRange(ScanUbisoft()));
        Try("désinstallation", () => found.AddRange(ScanUninstallEntries()));
        Try("Xbox", () => found.AddRange(ScanXbox()));
        Try("itch", () => found.AddRange(ScanItch()));
        Try("Windows", () => found.AddRange(ScanGameConfigStore()));

        var valid = found
            .Where(g => (g.Launcher == "Windows" || !string.IsNullOrWhiteSpace(g.Name)) && !NotGames.Any(n => g.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))
            .Select(g => g with { Name = CleanName(g.Name), Folder = g.Folder.Length > 0 ? NormalizeDir(g.Folder) : "", Exe = g.Exe != null ? Normalize(g.Exe) : null })
            .ToList();
        var byFolder = valid.Where(g => g.Folder.Length > 0 && IsSpecificFolder(g.Folder))
            .GroupBy(g => g.Folder).Select(gr => gr.First())
            .OrderByDescending(g => g.Folder.Length).ToList();
        var byExe = new Dictionary<string, LibraryGame>(StringComparer.Ordinal);
        foreach (var g in valid.Where(g => g.Exe != null)) byExe.TryAdd(g.Exe!, g);

        bool changed;
        lock (_gate)
        {
            changed = byFolder.Count != _byFolder.Count || byExe.Count != _byExe.Count;
            _byFolder = byFolder;
            _byExe = byExe;
            Games = byFolder.Concat(byExe.Values.Where(e => !byFolder.Any(f => e.Exe!.StartsWith(f.Folder, StringComparison.Ordinal))))
                .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            LastScan = DateTime.Now;
        }
        WatchFolders(steamDirs.Select(d => Path.Combine(d, "steamapps")).Append(EpicManifestDir));
        Log.Info($"Jeux installés trouvés : {string.Join(", ", Games.GroupBy(g => g.Launcher).Select(gr => $"{gr.Key} {gr.Count()}"))}");
        if (changed) Changed?.Invoke();
    }

    // ───────────────────────────── Steam ─────────────────────────────

    private static IEnumerable<LibraryGame> ScanSteam(List<string> libraries)
    {
        var steam = (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string)?.Replace('/', '\\')
                    ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
        if (steam == null || !Directory.Exists(steam)) yield break;
        libraries.Add(steam);
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
            foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
            {
                var p = m.Groups[1].Value.Replace(@"\\", @"\");
                if (Directory.Exists(p) && !libraries.Contains(p, StringComparer.OrdinalIgnoreCase)) libraries.Add(p);
            }
        var cache = Path.Combine(steam, "appcache", "librarycache");
        foreach (var lib in libraries)
        {
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                string text;
                try { text = File.ReadAllText(acf); } catch { continue; }
                string? Val(string key) { var m = Regex.Match(text, $"\"{key}\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase); return m.Success ? m.Groups[1].Value : null; }
                var id = Val("appid"); var name = Val("name"); var dir = Val("installdir");
                if (id == null || name == null || string.IsNullOrEmpty(dir)) continue;
                var (icon, cover) = SteamArt(cache, id);
                yield return new LibraryGame(name, "Steam", Path.Combine(apps, "common", dir), null, icon, cover, id);
            }
        }
    }

    /// <summary>Icône et jaquette dans le cache local de Steam (ancien et nouveau format du dossier librarycache).</summary>
    private static (string? icon, string? cover) SteamArt(string cache, string id)
    {
        if (!Directory.Exists(cache)) return (null, null);
        string? First(params string[] candidates) => candidates.FirstOrDefault(File.Exists);
        var sub = Path.Combine(cache, id);
        string? icon = First(Path.Combine(cache, $"{id}_icon.jpg"));
        if (icon == null && Directory.Exists(sub))
            icon = Directory.EnumerateFiles(sub, "*.jpg").FirstOrDefault(f => Regex.IsMatch(Path.GetFileNameWithoutExtension(f), "^[0-9a-f]{40}$"));
        var cover = First(Path.Combine(sub, "library_600x900.jpg"), Path.Combine(cache, $"{id}_library_600x900.jpg"),
                          Path.Combine(sub, "header.jpg"), Path.Combine(cache, $"{id}_header.jpg"));
        return (icon, cover);
    }

    // ───────────────────────────── Epic, GOG, Ubisoft ─────────────────────────────

    private static string EpicManifestDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");

    private static IEnumerable<LibraryGame> ScanEpic()
    {
        if (!Directory.Exists(EpicManifestDir)) yield break;
        foreach (var f in Directory.EnumerateFiles(EpicManifestDir, "*.item"))
        {
            LibraryGame? g = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(f));
                var r = doc.RootElement;
                string? S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                bool isGame = !r.TryGetProperty("AppCategories", out var cats) || cats.ValueKind != JsonValueKind.Array
                              || cats.EnumerateArray().Any(c => c.GetString() == "games");
                var dir = S("InstallLocation");
                if (isGame && !string.IsNullOrEmpty(dir))
                    g = new LibraryGame(S("DisplayName") ?? Path.GetFileName(dir), "Epic Games", dir, null, null, null, S("CatalogItemId"));
            }
            catch { }
            if (g != null) yield return g;
        }
    }

    private static IEnumerable<LibraryGame> ScanGog()
    {
        using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(@"SOFTWARE\GOG.com\Games");
        if (key == null) yield break;
        foreach (var id in key.GetSubKeyNames())
        {
            using var k = key.OpenSubKey(id);
            var dir = k?.GetValue("path") as string;
            var name = k?.GetValue("gameName") as string;
            if (!string.IsNullOrEmpty(dir) && !string.IsNullOrEmpty(name)) yield return new LibraryGame(name, "GOG", dir, null, null, null, id);
        }
    }

    private static IEnumerable<LibraryGame> ScanUbisoft()
    {
        using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(@"SOFTWARE\Ubisoft\Launcher\Installs");
        if (key == null) yield break;
        foreach (var id in key.GetSubKeyNames())
        {
            using var k = key.OpenSubKey(id);
            var dir = (k?.GetValue("InstallDir") as string)?.Replace('/', '\\').TrimEnd('\\');
            if (!string.IsNullOrEmpty(dir)) yield return new LibraryGame(Path.GetFileName(dir), "Ubisoft Connect", dir, null, null, null, id);
        }
    }

    // ───────────────────────────── EA, Battle.net, Riot, Rockstar, Amazon ─────────────────────────────

    /// <summary>Entrées « Programmes et fonctionnalités » créées par les launchers pour chacun de leurs jeux.</summary>
    private static IEnumerable<LibraryGame> ScanUninstallEntries()
    {
        var launchers = new (string Name, Func<string, string, string, bool> Match)[]
        {
            ("EA App", (u, p, _) => u.Contains("EAInstaller", StringComparison.OrdinalIgnoreCase) || u.Contains("EA Desktop", StringComparison.OrdinalIgnoreCase) || p.Equals("Electronic Arts", StringComparison.OrdinalIgnoreCase)),
            ("Battle.net", (u, _, _) => u.Contains("Battle.net", StringComparison.OrdinalIgnoreCase)),
            ("Riot", (u, _, _) => u.Contains("RiotClientServices", StringComparison.OrdinalIgnoreCase)),
            ("Rockstar", (_, p, _) => p.Contains("Rockstar Games", StringComparison.OrdinalIgnoreCase)),
            ("Amazon Games", (u, _, _) => u.Contains("Amazon Games", StringComparison.OrdinalIgnoreCase)),
        };
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var root = RegistryKey.OpenBaseKey(hive, view).OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (root == null) continue;
                foreach (var sub in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(sub);
                    var dir = k?.GetValue("InstallLocation") as string;
                    var name = k?.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(name)) continue;
                    var u = (k!.GetValue("UninstallString") as string) ?? "";
                    var p = (k.GetValue("Publisher") as string) ?? "";
                    var l = launchers.FirstOrDefault(x => x.Match(u, p, name));
                    if (l.Name != null) yield return new LibraryGame(name, l.Name, dir.Trim('"'));
                }
            }
    }

    // ───────────────────────────── Xbox, itch.io, Windows ─────────────────────────────

    private static IEnumerable<LibraryGame> ScanXbox()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            // Le fichier caché .GamingRoot donne le nom du dossier des jeux Xbox sur ce disque.
            var folder = "XboxGames";
            try
            {
                var marker = Path.Combine(drive.RootDirectory.FullName, ".GamingRoot");
                if (File.Exists(marker))
                {
                    var bytes = File.ReadAllBytes(marker);
                    if (bytes.Length > 8) { var s = Encoding.Unicode.GetString(bytes, 8, bytes.Length - 8).TrimEnd('\0'); if (s.Length > 0) folder = s.Trim('\\'); }
                }
            }
            catch { }
            var root = Path.Combine(drive.RootDirectory.FullName, folder);
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.EnumerateDirectories(root))
                yield return new LibraryGame(Path.GetFileName(dir), "Xbox", dir);
        }
    }

    private static IEnumerable<LibraryGame> ScanItch()
    {
        var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "itch", "apps");
        if (!Directory.Exists(apps)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(apps))
            yield return new LibraryGame(Path.GetFileName(dir).Replace('-', ' '), "itch.io", dir);
    }

    /// <summary>Jeux reconnus par Windows (Game Bar) : chemin complet de l'exécutable.</summary>
    private static IEnumerable<LibraryGame> ScanGameConfigStore()
    {
        using var root = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
        if (root == null) yield break;
        foreach (var sub in root.GetSubKeyNames())
        {
            using var k = root.OpenSubKey(sub);
            var exe = k?.GetValue("MatchedExeFullPath") as string;
            if (string.IsNullOrEmpty(exe) || exe.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)) continue;
            yield return new LibraryGame("", "Windows", "", exe);
        }
    }

    // ───────────────────────────── Surveillance ─────────────────────────────

    private void WatchFolders(IEnumerable<string> dirs)
    {
        lock (_watchers)
        {
            foreach (var dir in dirs.Where(Directory.Exists))
            {
                if (_watchers.Any(w => string.Equals(w.Path, dir, StringComparison.OrdinalIgnoreCase))) continue;
                try
                {
                    var w = new FileSystemWatcher(dir) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
                    w.Created += (_, _) => ScheduleRescan();
                    w.Deleted += (_, _) => ScheduleRescan();
                    w.Renamed += (_, _) => ScheduleRescan();
                    w.EnableRaisingEvents = true;
                    _watchers.Add(w);
                }
                catch (Exception ex) { Log.Debug($"Surveillance de {dir} : {ex.Message}"); }
            }
        }
    }

    private void ScheduleRescan()
    {
        _debounce?.Dispose();
        _debounce = new Timer(_ => Rescan(), null, TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
    }

    // ───────────────────────────── Chemins ─────────────────────────────

    public static string Normalize(string path)
    {
        try { path = Path.GetFullPath(path); } catch { }
        return path.ToLowerInvariant();
    }

    private static string NormalizeDir(string dir) => Normalize(dir).TrimEnd('\\') + "\\";

    /// <summary>Évite qu'un dossier trop général (racine d'un disque, Program Files…) fasse passer tout un disque pour un jeu.</summary>
    private static bool IsSpecificFolder(string dir)
    {
        var parts = dir.TrimEnd('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;
        string last = parts[^1];
        return last is not ("program files" or "program files (x86)" or "games" or "jeux" or "windows" or "users" or "programdata" or "steamapps" or "common");
    }

    public void Dispose()
    {
        _periodic?.Dispose();
        _debounce?.Dispose();
        lock (_watchers) { foreach (var w in _watchers) w.Dispose(); _watchers.Clear(); }
    }
}
