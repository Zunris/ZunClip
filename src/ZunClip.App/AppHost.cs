using System.Diagnostics;
using System.Text.Json;
using ZunClip.Core.Api;
using ZunClip.Core.Audio;
using ZunClip.Core.Config;
using ZunClip.Core.Encoders;
using ZunClip.Core.Export;
using ZunClip.Core.Hotkeys;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Library;
using ZunClip.Core.Media;
using ZunClip.Core.Recording;
using ZunClip.Core.Video;
using Microsoft.Win32;

namespace ZunClip.App;

/// <summary>
/// Cœur de l'application : relie le moteur d'enregistrement, la bibliothèque, la file d'export,
/// les raccourcis globaux, l'API locale, l'icône de notification et l'interface.
/// </summary>
public sealed class AppHost : IDisposable
{
    /// <summary>
    /// Mode test (variable ZUNCLIP_TEST=1) : fenêtre hors écran, aucun raccourci global ni son,
    /// commandes de pilotage de l'interface par le tube local. Sert aux tests automatisés.
    /// </summary>
    public static bool TestMode { get; } = Environment.GetEnvironmentVariable("ZUNCLIP_TEST") == "1";
    /// <summary>Commandes de test (capture de l'interface, script) fournies par la fenêtre.</summary>
    public static Func<string, string, Task<string>>? TestCommand { get; set; }

    public AppConfig Config { get; private set; }
    public RecorderEngine Engine { get; }
    public LibraryStore Library { get; }
    public ExportQueue Exports { get; } = new();
    public HotkeyManager Hotkeys { get; } = new();
    public List<string> HotkeyConflicts { get; private set; } = new();
    public IReadOnlyList<EncoderInfo> Encoders { get; private set; } = Array.Empty<EncoderInfo>();
    public string? GpuName { get; private set; }

    /// <summary>Événement à pousser vers l'interface (nom, données).</summary>
    public event Action<string, object?>? UiEvent;
    /// <summary>Le moteur a changé d'état (pour l'icône de la zone de notification).</summary>
    public event Action? TrayStateChanged;
    /// <summary>Notification visuelle à afficher (titre, texte, miniature éventuelle, enregistrement ?).</summary>
    public event Action<string, string, string?, bool>? Notify;
    /// <summary>Demande d'affichage de la fenêtre principale.</summary>
    public event Action? ShowRequested;

    /// <summary>Mises à jour automatiques (versions publiées sur GitHub).</summary>
    public Updater Updates { get; } = new();
    private System.Threading.Timer? _updateTimer;
    private string? _announced;

    private LocalApi? _api;
    private readonly System.Threading.Timer _statsTimer;
    private readonly System.Threading.Timer _cleanupTimer;
    private readonly CancellationTokenSource _cts = new();
    private volatile bool _metersOn;
    private System.Threading.Timer? _metersTimer;

    public AppHost()
    {
        Config = ConfigStore.Load();
        if (string.IsNullOrEmpty(Config.Library.RootFolder)) Config.Library.RootFolder = AppPaths.DefaultClipsDir;
        Directory.CreateDirectory(Config.Library.RootFolder);
        ExportQueue.FontPath = Path.Combine(AppPaths.AppDir, "Assets", "fonts", "Geist-Bold.ttf");
        LibraryStore.IconExtractor = IconTools.ExtractExeIcon;

        Library = new LibraryStore(Config.Library);
        Library.StartWatching();
        Library.Changed += (kind, id) => UiEvent?.Invoke("bibliotheque", new { kind, id });
        Task.Run(Library.Rescan);

        Engine = new RecorderEngine(Config) { AudioFactory = (c, g) => AudioEngine.Create(c, g) };
        Engine.Event += OnEngineEvent;
        // Détection des jeux : launchers, base Discord (mise à jour hebdomadaire, sauf en mode test), fenêtre active
        Engine.Games.Start(online: !TestMode);

        AudioEngine.KeyDown = Hotkeys.IsKeyDown;
        Hotkeys.Pressed += b => _ = Task.Run(() => RunAction(b.Action, b.Seconds));
        ApplyHotkeys();

        Exports.Changed += j => UiEvent?.Invoke("export", Dto.Job(j));
        Exports.Completed += OnExportCompleted;

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.DisplaySettingsChanged += (_, _) => { Log.Info("Configuration des écrans modifiée"); UiEvent?.Invoke("ecrans", null); };

        ApplyApi();
        CommandPipe.Serve(HandlePipeCommand, _cts.Token);

        _statsTimer = new System.Threading.Timer(_ => PushStats(), null, 1000, 1000);
        _cleanupTimer = new System.Threading.Timer(_ => Library.AutoCleanup(), null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(6));

        // Détection des encodeurs en arrière-plan (quelques centaines de ms)
        Task.Run(DetectEncoders);

        if (Config.General.LowProcessPriority)
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        // Les threads de capture et d'encodage ont leur propre priorité (MMCSS) : seuls l'interface et les tâches
        // de fond passent en dessous du jeu.

        if (Config.Buffer.Enabled) Engine.Start();
        Task.Run(RecoverInterrupted);

        // Mises à jour : 20 s après le démarrage, puis toutes les 6 heures (si l'option est activée).
        Updates.Changed += OnUpdateChanged;
        if (Updates.Available && !TestMode)
            _updateTimer = new System.Threading.Timer(_ => { if (Config.General.CheckForUpdates) _ = Updates.CheckAsync(); },
                null, TimeSpan.FromSeconds(20), TimeSpan.FromHours(6));
        if (Updates.Pending) OnUpdateChanged();
    }

    /// <summary>Mode capture bureau : filme tout l'écran (bureau, navigateur…) au lieu du seul jeu, puis l'inverse.</summary>
    public void ToggleDesktopCapture()
    {
        if (Engine.IsRecording) { Notify?.Invoke("Enregistrement en cours", "Arrêtez l'enregistrement avant de changer de mode de capture.", null, false); return; }
        var cfg = ConfigStore.Clone(Config);
        bool desktop = cfg.Capture.Mode != CaptureMode.Monitor;
        cfg.Capture.Mode = desktop ? CaptureMode.Monitor : CaptureMode.ActiveGame;
        SetConfig(cfg);
        Notify?.Invoke(desktop ? "Capture du bureau" : "Capture du jeu",
            desktop ? "Tout l'écran est filmé, même hors jeu." : "Seul le jeu au premier plan est filmé.", null, false);
    }

    /// <summary>« Ajouter ce jeu » (menu de la zone de notification) : force la détection du programme utilisé juste avant.</summary>
    public string? AddForegroundGame()
    {
        var app = Engine.Games.LastForegroundApp;
        if (app == null) return null;
        var cfg = ConfigStore.Clone(Config);
        string name = Engine.Games.SuggestName(app);
        cfg.Games.Excluded.RemoveAll(e => e.Equals(app.ExeName, StringComparison.OrdinalIgnoreCase));
        cfg.Games.CustomGames.RemoveAll(g => g.Exe.Equals(app.ExeName, StringComparison.OrdinalIgnoreCase));
        cfg.Games.CustomGames.Add(new GameEntry { Exe = app.ExeName, Name = name });
        SetConfig(cfg);
        Engine.Games.ClearCache();
        Notify?.Invoke("Jeu ajouté", $"{name} sera reconnu comme un jeu.", null, false);
        return name;
    }

    /// <summary>« Ignorer ce jeu » : le programme utilisé juste avant ne sera plus jamais pris pour un jeu.</summary>
    public string? IgnoreForegroundGame()
    {
        var app = Engine.Games.LastForegroundApp;
        if (app == null) return null;
        var cfg = ConfigStore.Clone(Config);
        cfg.Games.CustomGames.RemoveAll(g => g.Exe.Equals(app.ExeName, StringComparison.OrdinalIgnoreCase));
        if (!cfg.Games.Excluded.Contains(app.ExeName, StringComparer.OrdinalIgnoreCase)) cfg.Games.Excluded.Add(app.ExeName);
        SetConfig(cfg);
        Engine.Games.ClearCache();
        Notify?.Invoke("Programme ignoré", $"{app.ExeName} ne sera plus pris pour un jeu.", null, false);
        return app.ExeName;
    }

    private void OnUpdateChanged()
    {
        UiEvent?.Invoke("maj", Updates.Dto());
        // Une seule notification par nouvelle version
        if (Updates.Status == "pret" && Updates.NewVersion != null && _announced != Updates.NewVersion)
        {
            _announced = Updates.NewVersion;
            Notify?.Invoke($"Mise à jour {Updates.NewVersion} disponible",
                "Ouvrez ZunClip et cliquez sur « Faire la mise à jour ». Sinon, elle s'installera à la fermeture.", null, false);
        }
    }

    /// <summary>Enregistrements coupés par un plantage ou une coupure : récupérés et rangés dans la bibliothèque.</summary>
    private async Task RecoverInterrupted()
    {
        try
        {
            var list = await Recovery.RecoverAllAsync(Config.Video.AutoConvertToMp4);
            foreach (var r in list)
            {
                long id = Library.Add(r.Path, "enregistrement", r.Game, "", r.Started, r.Duration);
                Library.SetNote(id, "Récupéré après une interruption de ZunClip.");
            }
            if (list.Count > 0)
                Notify?.Invoke(list.Count == 1 ? "Enregistrement récupéré" : $"{list.Count} enregistrements récupérés",
                    "Il avait été interrompu. Il est dans la bibliothèque.", null, false);
        }
        catch (Exception ex) { Log.Warn("Récupération des enregistrements", ex); }
    }

    private void DetectEncoders()
    {
        try
        {
            FF.EnsureLoaded();
            using var gpu = GraphicsDevice.Create(Config.Capture.Adapter);
            GpuName = gpu.Info.Name;
            Encoders = EncoderCatalog.GetAvailable(gpu);
            Log.Info($"Encodeurs disponibles : {string.Join(", ", Encoders.Select(e => e.Name))}");
            UiEvent?.Invoke("encodeurs", Encoders.Select(Dto.Encoder).ToList());
        }
        catch (Exception ex) { Log.Warn("Détection des encodeurs", ex); }
    }

    /// <summary>Meilleur encodeur pour un export (matériel si possible).</summary>
    public string EncoderFor(string codec, bool hardware)
    {
        if (hardware)
        {
            var vc = codec switch { "hevc" => VideoCodec.Hevc, "av1" => VideoCodec.Av1, "h264" => VideoCodec.H264, _ => (VideoCodec?)null };
            var e = vc == null ? null : Encoders.Where(x => x.IsHardware && x.Codec == vc && !x.Name.EndsWith("_mf")).OrderByDescending(x => x.Priority).FirstOrDefault();
            if (e != null) return e.Name;
        }
        return ExportPlanner.DefaultEncoder(codec);
    }

    // ───────────────────────────── Configuration ─────────────────────────────

    /// <summary>Applique et enregistre une nouvelle configuration. Renvoie les conflits de raccourcis.</summary>
    public List<string> SetConfig(AppConfig cfg)
    {
        ConfigStore.Normalize(cfg);
        if (string.IsNullOrEmpty(cfg.Library.RootFolder)) cfg.Library.RootFolder = AppPaths.DefaultClipsDir;
        var old = Config;
        Config = cfg;
        ConfigStore.Save(cfg);
        Engine.ApplyConfig(cfg);
        Library.UpdateConfig(cfg.Library);
        ApplyHotkeys();
        if (old.Api.Enabled != cfg.Api.Enabled || old.Api.Port != cfg.Api.Port || old.Api.Token != cfg.Api.Token) ApplyApi();
        if (old.Ui.StartWithWindows != cfg.Ui.StartWithWindows) StartupRegistration.Set(cfg.Ui.StartWithWindows);
        if (old.Capture.Adapter != cfg.Capture.Adapter) Task.Run(DetectEncoders);
        if (cfg.Buffer.Enabled && !old.Buffer.Enabled) Engine.Start();
        if (!cfg.Buffer.Enabled && old.Buffer.Enabled && !Engine.IsRecording) Engine.Stop();
        try { Process.GetCurrentProcess().PriorityClass = cfg.General.LowProcessPriority ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal; } catch { }
        UiEvent?.Invoke("config", cfg);
        return HotkeyConflicts;
    }

    private void ApplyHotkeys()
    {
        if (TestMode) return;
        var ptt = Config.Audio.Sources.Where(s => s.Enabled && s.PushToTalk && !string.IsNullOrEmpty(s.PushToTalkKey)).Select(s => s.PushToTalkKey);
        HotkeyConflicts = Hotkeys.Apply(Config.Hotkeys.Where(h => h.Enabled), ptt);
        if (HotkeyConflicts.Count > 0) Log.Warn("Raccourcis en conflit : " + string.Join(" ; ", HotkeyConflicts));
    }

    private void ApplyApi()
    {
        _api?.Dispose();
        _api = null;
        if (!Config.Api.Enabled) return;
        try { _api = new LocalApi(Config.Api.Port, Config.Api.Token, HandleApi); }
        catch (Exception ex)
        {
            Log.Warn($"API locale : port {Config.Api.Port} indisponible", ex);
            UiEvent?.Invoke("toast", new { kind = "error", text = $"L'API locale n'a pas pu démarrer : le port {Config.Api.Port} est déjà utilisé." });
        }
    }

    // ───────────────────────────── Actions (raccourcis, tray, API, CLI) ─────────────────────────────

    public async Task RunAction(HotkeyAction action, int seconds = 0)
    {
        try
        {
            switch (action)
            {
                case HotkeyAction.SaveClip: await SaveClip(seconds); break;
                case HotkeyAction.ToggleRecording: Engine.ToggleRecording(); break;
                case HotkeyAction.Screenshot: await Engine.TakeScreenshotAsync(); break;
                case HotkeyAction.Marker: Engine.AddMarker(); break;
                case HotkeyAction.ToggleMic:
                    bool muted = AudioEngine.ToggleMic();
                    Notify?.Invoke(muted ? "Micro coupé" : "Micro réactivé", "", null, false);
                    UiEvent?.Invoke("micro", new { muted });
                    break;
                case HotkeyAction.ToggleBuffer: ToggleBuffer(); break;
                case HotkeyAction.ToggleDesktopCapture: ToggleDesktopCapture(); break;
            }
        }
        catch (UserFacingException ex) { Notify?.Invoke("Action impossible", ex.Message, null, false); }
        catch (Exception ex) { Log.Error($"Action {action}", ex); }
    }

    public async Task<SavedMedia?> SaveClip(int seconds)
    {
        if (Engine.State == EngineState.WaitingForGame)
        {
            Notify?.Invoke("Aucun jeu détecté", "ZunClip filme uniquement le jeu. Lancez un jeu, ou passez en capture du bureau (Alt+P si activé).", null, false);
            return null;
        }
        if (Engine.State != EngineState.Running)
        {
            Notify?.Invoke("Buffer inactif", "Activez le replay buffer pour sauvegarder des clips.", null, false);
            return null;
        }
        return await Engine.SaveClipAsync(seconds);
    }

    public void ToggleBuffer()
    {
        if (Engine.State is EngineState.Running or EngineState.Starting or EngineState.Restarting or EngineState.WaitingForGame)
        {
            if (Engine.IsRecording) { Notify?.Invoke("Enregistrement en cours", "Arrêtez l'enregistrement avant de couper le buffer.", null, false); return; }
            Engine.Stop();
            Notify?.Invoke("Buffer désactivé", "Les clips ne sont plus enregistrés.", null, false);
        }
        else
        {
            Engine.Start();
            Notify?.Invoke("Buffer activé", $"Les {Config.Buffer.DurationSeconds} dernières secondes sont gardées.", null, false);
        }
    }

    private string HandlePipeCommand(string cmd)
    {
        var parts = cmd.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        string name = parts.Length > 0 ? parts[0].ToLowerInvariant() : "";
        int.TryParse(parts.Length > 1 ? parts[1] : "0", out int arg);
        switch (name)
        {
            case "afficher": ShowRequested?.Invoke(); return "ok";
            case "save": _ = RunAction(HotkeyAction.SaveClip, arg); return "ok : sauvegarde demandée";
            case "record": _ = RunAction(HotkeyAction.ToggleRecording); return "ok";
            case "screenshot": _ = RunAction(HotkeyAction.Screenshot); return "ok";
            case "marker": _ = RunAction(HotkeyAction.Marker); return "ok";
            case "mic": _ = RunAction(HotkeyAction.ToggleMic); return "ok";
            case "buffer": _ = RunAction(HotkeyAction.ToggleBuffer); return "ok";
            case "etat": return "ok " + JsonSerializer.Serialize(Engine.GetStats());
            case "test" when TestMode && TestCommand != null:
            {
                var rest = parts.Length > 1 ? parts[1] : "";
                var sp = rest.IndexOf(' ');
                var sub = sp < 0 ? rest : rest[..sp];
                var arg2 = sp < 0 ? "" : rest[(sp + 1)..];
                try { return "ok " + TestCommand(sub, arg2).GetAwaiter().GetResult(); }
                catch (Exception ex) { return "erreur : " + ex.Message; }
            }
            default: return "erreur : commande inconnue";
        }
    }

    private object? HandleApi(string cmd, IReadOnlyDictionary<string, string> q)
    {
        int seconds = q.TryGetValue("secondes", out var s) && int.TryParse(s, out var v) ? v : q.TryGetValue("seconds", out s) && int.TryParse(s, out v) ? v : 0;
        switch (cmd)
        {
            case "clip": _ = RunAction(HotkeyAction.SaveClip, seconds); return new { ok = true };
            case "enregistrement": _ = RunAction(HotkeyAction.ToggleRecording); return new { ok = true, enregistrement = !Engine.IsRecording };
            case "capture": _ = RunAction(HotkeyAction.Screenshot); return new { ok = true };
            case "marqueur": _ = RunAction(HotkeyAction.Marker); return new { ok = true };
            case "micro": _ = RunAction(HotkeyAction.ToggleMic); return new { ok = true };
            case "buffer": _ = RunAction(HotkeyAction.ToggleBuffer); return new { ok = true };
            case "etat":
                var st = Engine.GetStats();
                return new { etat = st.State.ToString(), jeu = st.Game, enregistrement = st.Recording, buffer_secondes = st.BufferAvailable.TotalSeconds, micro_coupe = AudioEngine.MicMutedByHotkey };
            default: return null;
        }
    }

    // ───────────────────────────── Événements du moteur ─────────────────────────────

    private void OnEngineEvent(EngineEvent e)
    {
        UiEvent?.Invoke("moteur", new { kind = e.Kind.ToString(), message = e.Message });
        _api?.Broadcast(new { evenement = e.Kind.ToString(), message = e.Message, fichier = e.Media?.Path });
        switch (e.Kind)
        {
            case EngineEventKind.StateChanged:
            case EngineEventKind.RecordingStarted:
                TrayStateChanged?.Invoke();
                if (e.Kind == EngineEventKind.RecordingStarted) Notify?.Invoke("Enregistrement démarré", "Appuyez à nouveau sur le raccourci pour l'arrêter.", null, true);
                break;
            case EngineEventKind.ClipSaved:
            case EngineEventKind.RecordingStopped:
            case EngineEventKind.ScreenshotSaved:
                TrayStateChanged?.Invoke();
                if (e.Media != null) OnMediaSaved(e);
                break;
            case EngineEventKind.ClipFailed:
            case EngineEventKind.Error:
                Notify?.Invoke(e.Kind == EngineEventKind.ClipFailed ? "Clip non sauvegardé" : "Erreur de capture", e.Message, null, false);
                break;
            case EngineEventKind.Warning:
                UiEvent?.Invoke("toast", new { kind = "warning", text = e.Message });
                break;
            case EngineEventKind.GameChanged:
                var g = Engine.CurrentGame;
                if (g != null) Task.Run(() => Library.RememberGame(g.Name, g.ExeName, g.ExePath, g.Icon));
                break;
        }
    }

    private void OnMediaSaved(EngineEvent e)
    {
        var m = e.Media!;
        string kind = m.Kind switch { "clip" => "clip", "capture" => "capture", _ => "enregistrement" };
        long id = Library.Add(m.Path, kind, m.Game, m.GameExe, m.Created, m.Duration.TotalSeconds, m.Markers);
        var game = Engine.CurrentGame;
        if (game != null && game.ExeName == m.GameExe) Task.Run(() => Library.RememberGame(game.Name, game.ExeName, game.ExePath, game.Icon));
        if (!Config.Notifications.Enabled) return;
        string title = kind switch { "clip" => "Clip sauvegardé", "capture" => "Capture d'écran enregistrée", _ => "Enregistrement terminé" };
        string detail = kind == "capture" ? m.Game : $"{m.Game} · {Dto.FormatDuration(m.Duration.TotalSeconds)}";
        // La miniature d'une vidéo est générée en arrière-plan : on attend un peu qu'elle soit prête.
        Task.Run(async () =>
        {
            string? thumb = kind == "capture" ? m.Path : null;
            for (int i = 0; i < 12 && thumb == null; i++)
            {
                await Task.Delay(150);
                thumb = Library.Get(id)?.Thumb;
            }
            Notify?.Invoke(title, detail, thumb, false);
        });
    }

    private void OnExportCompleted(ExportJob job)
    {
        foreach (var f in job.Outputs)
        {
            var src = job.Request.Project.Segments.FirstOrDefault();
            var srcItem = src != null ? Library.Get(src.MediaId) : null;
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (LibraryStore.VideoExtensions.Contains(ext) || ext is ".gif" or ".webp")
                Library.Add(f, "export", srcItem?.Game ?? "Exports", srcItem?.GameExe ?? "", DateTime.Now, job.Request.Project.Duration);
        }
        if (Config.Notifications.Enabled)
            Notify?.Invoke("Export terminé", $"{job.Title} · {job.OutputBytes / 1e6:0.0} Mo", null, false);
    }

    // ───────────────────────────── Statistiques et VU-mètres ─────────────────────────────

    private void PushStats()
    {
        try
        {
            var s = Engine.GetStats();
            UiEvent?.Invoke("stats", Dto.Stats(s));
        }
        catch { }
    }

    /// <summary>VU-mètres en direct (20 fois par seconde) tant que l'écran audio est ouvert.</summary>
    public void SetMeters(bool on)
    {
        _metersOn = on;
        if (on && _metersTimer == null)
            _metersTimer = new System.Threading.Timer(_ =>
            {
                if (!_metersOn) return;
                var levels = AudioEngine.Current?.GetLevels();
                UiEvent?.Invoke("niveaux", levels?.Select(l => new { l.Id, l.Name, peak = Math.Round(l.PeakDb, 1), rms = Math.Round(l.RmsDb, 1), l.Muted, l.Active, l.Status }).ToList());
            }, null, 0, 50);
        if (!on && _metersTimer != null) { _metersTimer.Dispose(); _metersTimer = null; }
    }

    // ───────────────────────────── Veille, verrouillage ─────────────────────────────

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) { Log.Info("Mise en veille"); Engine.Pause("mise en veille"); }
        if (e.Mode == PowerModes.Resume)
        {
            Log.Info("Sortie de veille");
            // Le pilote graphique a besoin d'un instant après la reprise.
            Task.Delay(4000).ContinueWith(_ => Engine.Resume());
        }
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        switch (e.Reason)
        {
            case SessionSwitchReason.SessionLock when Config.General.PauseOnLock:
            case SessionSwitchReason.ConsoleDisconnect:
                Engine.Pause(e.Reason == SessionSwitchReason.SessionLock ? "session verrouillée" : "changement d'utilisateur");
                break;
            case SessionSwitchReason.SessionUnlock:
            case SessionSwitchReason.ConsoleConnect:
                Task.Delay(1500).ContinueWith(_ => Engine.Resume());
                break;
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _statsTimer.Dispose();
        _cleanupTimer.Dispose();
        _metersTimer?.Dispose();
        _updateTimer?.Dispose();
        _api?.Dispose();
        try { Engine.Dispose(); } catch (Exception ex) { Log.Warn("Arrêt du moteur", ex); }
        Hotkeys.Dispose();
        Exports.Dispose();
        Library.Dispose();
    }
}

/// <summary>Lancement au démarrage de Windows (clé « Run » de l'utilisateur, sans droits administrateur).</summary>
public static class StartupRegistration
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "ZunClip";

    public static void Set(bool enabled)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key, true) ?? Registry.CurrentUser.CreateSubKey(Key);
            if (enabled) k.SetValue(Name, $"\"{Environment.ProcessPath}\" --demarrage");
            else k.DeleteValue(Name, false);
        }
        catch (Exception ex) { Log.Warn("Démarrage avec Windows", ex); }
    }

    public static bool IsSet()
    {
        using var k = Registry.CurrentUser.OpenSubKey(Key);
        return k?.GetValue(Name) != null;
    }
}
