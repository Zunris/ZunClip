using ZunClip.Core.Api;
using ZunClip.Core.Config;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Recording;

namespace ZunClip.App;

/// <summary>
/// Point d'entrée. Une seule instance : un second lancement affiche simplement la fenêtre existante.
/// Options : --demarrage (lancé avec Windows : reste dans la zone de notification), --cache (démarre masqué).
/// </summary>
public static class Program
{
    private static AppHost? _host;
    private static MainForm? _form;
    private static NotifyIcon? _tray;
    private static NotificationWindow? _notif;
    private static Mutex? _mutex;

    [STAThread]
    public static int Main(string[] args)
    {
        // Installation, mise à jour et désinstallation (Velopack) : doit passer avant tout le reste.
        Velopack.VelopackApp.Build().Run();

        _mutex = new Mutex(true, $"Local\\ZunClip-{Environment.UserName}{Environment.GetEnvironmentVariable("ZUNCLIP_INSTANCE")}", out bool first);
        if (!first)
        {
            CommandPipe.SendAsync("afficher").GetAwaiter().GetResult();
            return 0;
        }

        AppPaths.EnsureCreated();
        Log.Init(AppPaths.LogDir);
        Log.Info($"Démarrage de ZunClip {Application.ProductVersion} ({(AppPaths.IsPortable ? "portable" : "installé")}) — Windows {Environment.OSVersion.Version}");
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error("Erreur dans l'interface", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { Log.Error("Erreur fatale", e.ExceptionObject as Exception); Log.Flush(); };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Warn("Tâche en arrière-plan", e.Exception); e.SetObserved(); };

        try
        {
            _host = new AppHost();
        }
        catch (Exception ex)
        {
            Log.Error("Démarrage impossible", ex);
            Log.Flush();
            MessageBox.Show($"ZunClip n'a pas pu démarrer.\n\n{(ex is UserFacingException u ? u.Message : ex.Message)}\n\nLe détail est dans les journaux : {AppPaths.LogDir}",
                "ZunClip", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        _form = new MainForm(_host);
        _notif = new NotificationWindow();
        _notif.SetAccent(_host.Config.Ui.Accent);
        _ = _notif.Handle;
        _ = _form.Handle; // crée la fenêtre (et le thread d'interface) même si elle reste cachée

        bool hidden = args.Contains("--demarrage") && _host.Config.Ui.StartMinimized || args.Contains("--cache");
        if (!_host.Config.Ui.FirstRunDone) hidden = false;

        CreateTray();
        _host.TrayStateChanged += () => _form.BeginInvoke(UpdateTray);
        _host.ShowRequested += () => _form.BeginInvoke(_form.ShowAndActivate);
        _host.Notify += (title, detail, thumb, rec) => _form.BeginInvoke(() =>
        {
            var n = _host.Config.Notifications;
            if (AppHost.TestMode) { Log.Info($"[test] notification : {title} {detail}"); _form.Post(new { evt = "notification", data = new { title, detail } }); return; }
            if (!n.Enabled) return;
            if (n.Popup) _notif!.ShowNotification(title, detail, thumb, rec, n.Sound, n.SoundVolume);
            else if (n.Sound) _notif!.ShowNotification(title, detail, thumb, rec, true, n.SoundVolume);
            _form.Post(new { evt = "notification", data = new { title, detail } });
        });
        _host.UiEvent += (name, data) => { if (name == "config") _form.BeginInvoke(() => { _notif!.SetAccent(_host.Config.Ui.Accent); UpdateTray(); }); };

        if (AppHost.TestMode)
        {
            _form.StartPosition = FormStartPosition.Manual;
            _form.ShowInTaskbar = false;
            _form.Location = new Point(-20000, -20000);
            _form.Size = new Size(1440, 900);
            AppHost.TestCommand = _form.RunTestCommand;
            hidden = false;
        }
        if (!hidden) _form.Show();
        Application.Run();
        return 0;
    }

    private static void CreateTray()
    {
        _tray = new NotifyIcon { Visible = !AppHost.TestMode, Text = "ZunClip" };
        var menu = new ContextMenuStrip { ShowImageMargin = false, RenderMode = ToolStripRenderMode.System };
        menu.Items.Add("Ouvrir ZunClip", null, (_, _) => _form!.ShowAndActivate());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Sauvegarder un clip", null, (_, _) => _ = _host!.RunAction(HotkeyAction.SaveClip));
        var rec = menu.Items.Add("Démarrer l'enregistrement", null, (_, _) => _ = _host!.RunAction(HotkeyAction.ToggleRecording));
        menu.Items.Add("Capture d'écran", null, (_, _) => _ = _host!.RunAction(HotkeyAction.Screenshot));
        var buf = menu.Items.Add("Désactiver le buffer", null, (_, _) => _host!.ToggleBuffer());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Ouvrir le dossier des clips", null, (_, _) => System.Diagnostics.Process.Start("explorer.exe", $"\"{_host!.Config.Library.RootFolder}\""));
        menu.Items.Add(new ToolStripSeparator());
        // Programme utilisé juste avant d'ouvrir ce menu : forcer ou exclure sa détection comme jeu
        var addGame = menu.Items.Add("Ajouter ce jeu", null, (_, _) => _host!.AddForegroundGame());
        var ignoreGame = menu.Items.Add("Ignorer ce jeu", null, (_, _) => _host!.IgnoreForegroundGame());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quitter", null, (_, _) => Quit());
        menu.Opening += (_, _) =>
        {
            rec.Text = _host!.Engine.IsRecording ? "Arrêter l'enregistrement" : "Démarrer l'enregistrement";
            buf.Text = _host.Engine.State is EngineState.Running or EngineState.Starting or EngineState.WaitingForGame ? "Désactiver le buffer" : "Activer le buffer";
            var app = _host.Engine.Games.LastForegroundApp;
            addGame.Visible = ignoreGame.Visible = app != null;
            if (app != null)
            {
                string label = app.ExeName.Length > 32 ? app.ExeName[..32] + "…" : app.ExeName;
                bool isCustom = _host.Config.Games.CustomGames.Any(g => g.Exe.Equals(app.ExeName, StringComparison.OrdinalIgnoreCase));
                bool isIgnored = _host.Config.Games.Excluded.Contains(app.ExeName, StringComparer.OrdinalIgnoreCase);
                addGame.Text = isCustom ? $"« {label} » est dans vos jeux" : $"Ajouter ce jeu ({label})";
                addGame.Enabled = !isCustom;
                ignoreGame.Text = isIgnored ? $"« {label} » est ignoré" : $"Ignorer ce jeu ({label})";
                ignoreGame.Enabled = !isIgnored;
            }
        };
        _tray.ContextMenuStrip = menu;
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) _form!.ShowAndActivate(); };
        UpdateTray();
    }

    private static IconTools.TrayState _lastTray = (IconTools.TrayState)(-1);

    private static void UpdateTray()
    {
        if (_tray == null || _host == null) return;
        var e = _host.Engine;
        var state = e.IsRecording ? IconTools.TrayState.Recording
            : e.State is EngineState.Running or EngineState.WaitingForGame ? IconTools.TrayState.Buffer
            : e.State is EngineState.Error or EngineState.Restarting ? IconTools.TrayState.Error
            : IconTools.TrayState.Idle;
        string text = state switch
        {
            IconTools.TrayState.Recording => "ZunClip — enregistrement en cours",
            IconTools.TrayState.Buffer => $"ZunClip — buffer actif ({_host.Config.Buffer.DurationSeconds} s)",
            IconTools.TrayState.Error => "ZunClip — problème de capture",
            _ => "ZunClip — buffer arrêté",
        };
        _tray.Text = text.Length > 63 ? text[..63] : text;
        if (state == _lastTray) return;
        _lastTray = state;
        var old = _tray.Icon;
        _tray.Icon = IconTools.TrayIcon(state, SystemInformation.SmallIconSize.Width * (_form?.DeviceDpi ?? 96) / 96 >= 24 ? 32 : 16);
        old?.Dispose();
    }

    /// <summary>Ferme ZunClip ; une mise à jour téléchargée est installée à ce moment-là (et ZunClip relancé si demandé).</summary>
    public static void Quit(bool restartForUpdate = false)
    {
        Log.Info("Fermeture de ZunClip");
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        if (_form != null) { _form.ReallyClose = true; _form.Close(); }
        _notif?.Dispose();
        try { _host?.Dispose(); } catch (Exception ex) { Log.Warn("Fermeture", ex); }
        _host?.Updates.ApplyOnExit(restartForUpdate);
        Log.Flush();
        Application.Exit();
    }
}
