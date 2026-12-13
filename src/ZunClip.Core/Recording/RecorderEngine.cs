using ZunClip.Core.Buffer;
using ZunClip.Core.Config;
using ZunClip.Core.Encoders;
using ZunClip.Core.Games;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;
using ZunClip.Core.Mux;
using ZunClip.Core.Video;

namespace ZunClip.Core.Recording;

public enum EngineState { Stopped, Starting, Running, Restarting, Paused, Error, WaitingForGame }

public enum EngineEventKind
{
    StateChanged, ClipSaving, ClipSaved, ClipFailed, RecordingStarted, RecordingStopped,
    ScreenshotSaved, MarkerAdded, Warning, Error, GameChanged, MicToggled, Info,
}

/// <summary>Fichier produit par le moteur (clip, enregistrement, capture d'écran).</summary>
public sealed record SavedMedia(string Path, string Kind, string Game, string GameExe, TimeSpan Duration, long SizeBytes, DateTime Created, IReadOnlyList<double> Markers);

public sealed record EngineEvent(EngineEventKind Kind, string Message, SavedMedia? Media = null);

/// <summary>Statistiques en direct (affichées dans l'interface et l'overlay de performances).</summary>
public sealed record EngineStats(
    EngineState State, string Source, string Encoder, int Width, int Height, int Fps, double CaptureFps,
    double AvgFrameMs, long FramesEncoded, long FramesDuplicated, long FramesSkipped,
    TimeSpan BufferAvailable, TimeSpan BufferTarget, long BufferBytes, string BufferStorage,
    bool Recording, TimeSpan RecordingElapsed, long RecordingBytes, string? Game, int AudioTracks,
    double ProcessCpuPercent, long ProcessMemoryBytes);

/// <summary>
/// Moteur d'enregistrement : orchestre la session de capture, le replay buffer, l'enregistrement long,
/// les captures d'écran, la détection des jeux et la reprise automatique après une erreur.
/// Toutes les erreurs sont converties en événements lisibles : le moteur ne fait jamais planter l'application.
/// </summary>
public sealed class RecorderEngine : IDisposable
{
    private readonly object _gate = new();
    private AppConfig _cfg;
    private CaptureSession? _session;
    private ReplayBuffer? _buffer;
    private BufferStorage _bufferKind;
    private string _bufferDir = "";
    private LiveRecording? _recording;
    private readonly GameDetector _games;
    private GameInfo? _currentGame;
    private GameInfo? _sessionGame;
    private readonly Thread _housekeeping;
    private volatile bool _disposed;
    private volatile bool _wantRunning;
    private bool _autoStartedForGame;
    private bool _batteryLowEnd;
    private bool _batteryPaused;
    private int _restartAttempts;
    private long _nextRestartTick;
    private readonly List<long> _markers = new();
    private readonly System.Diagnostics.Process _self = System.Diagnostics.Process.GetCurrentProcess();
    private TimeSpan _lastCpu;
    private long _lastCpuTick;
    private double _cpuPercent;

    /// <summary>Fabrique de la capture audio (fournie par l'application ; null = pas d'audio).</summary>
    public Func<AppConfig, GameInfo?, IAudioCapture?>? AudioFactory { get; set; }

    public EngineState State { get; private set; } = EngineState.Stopped;
    public event Action<EngineEvent>? Event;
    public AppConfig Config => _cfg;
    public GameDetector Games => _games;
    private volatile bool _gameCheckRequested;
    public bool IsRecording => _recording != null;
    public GameInfo? CurrentGame => _currentGame;

    public RecorderEngine(AppConfig cfg)
    {
        _cfg = cfg;
        _games = new GameDetector(() => _cfg.Games);
        // Changement de fenêtre active signalé par Windows : contrôle du jeu immédiat (sinon toutes les 5 s, pour les fermetures).
        _games.ForegroundChanged += () => _gameCheckRequested = true;
        _housekeeping = new Thread(HousekeepingLoop) { IsBackground = true, Name = "Surveillance", Priority = ThreadPriority.BelowNormal };
        _housekeeping.Start();
    }

    private void Raise(EngineEventKind kind, string msg, SavedMedia? media = null)
    {
        if (kind is EngineEventKind.Warning or EngineEventKind.Error or EngineEventKind.ClipFailed) Log.Warn(msg);
        else Log.Info(msg);
        try { Event?.Invoke(new EngineEvent(kind, msg, media)); } catch (Exception ex) { Log.Warn("Abonné aux événements du moteur", ex); }
    }

    private void SetState(EngineState s)
    {
        if (State == s) return;
        State = s;
        Raise(EngineEventKind.StateChanged, s switch
        {
            EngineState.Running => "Capture en cours",
            EngineState.Stopped => "Capture arrêtée",
            EngineState.Starting => "Démarrage de la capture…",
            EngineState.Restarting => "Redémarrage de la capture…",
            EngineState.Paused => "Capture en pause",
            EngineState.WaitingForGame => "En attente d'un jeu",
            _ => "Erreur de capture",
        });
    }

    // ───────────────────────────── Démarrage / arrêt ─────────────────────────────

    /// <summary>Démarre la capture (replay buffer). Sans effet si elle tourne déjà.</summary>
    public void Start()
    {
        _wantRunning = true;
        lock (_gate)
        {
            if (_session != null) return;
            StartSessionLocked();
        }
    }

    public void Stop()
    {
        _wantRunning = false;
        lock (_gate)
        {
            StopRecordingLocked();
            StopSessionLocked();
            SetState(EngineState.Stopped);
        }
    }

    /// <summary>Applique une nouvelle configuration (redémarre la capture si nécessaire).</summary>
    public void ApplyConfig(AppConfig cfg)
    {
        lock (_gate)
        {
            bool restart = _session != null && NeedsRestart(_cfg, cfg);
            _cfg = cfg;
            if (_buffer != null) _buffer.DurationHns = TimeSpan.FromSeconds(EffectiveBufferSeconds()).Ticks;
            if (restart)
            {
                if (_recording != null)
                {
                    Raise(EngineEventKind.Info, "Les nouveaux réglages vidéo/audio s'appliqueront à la fin de l'enregistrement en cours.");
                    return;
                }
                SetState(EngineState.Restarting);
                StopSessionLocked();
                StartSessionLocked();
            }
        }
    }

    private static bool NeedsRestart(AppConfig a, AppConfig b)
    {
        string Key(AppConfig c) => System.Text.Json.JsonSerializer.Serialize(new object[] { c.Capture, c.Video, c.Audio, c.Buffer.Storage, c.Buffer.DiskFolder, c.General.LowEndMode }, ConfigStore.Json);
        return Key(a) != Key(b);
    }

    private int EffectiveBufferSeconds()
    {
        var profile = ActiveProfile(_sessionGame);
        return Math.Clamp(profile?.BufferSeconds ?? _cfg.Buffer.DurationSeconds, 10, 1200);
    }

    private GameProfile? ActiveProfile(GameInfo? game) =>
        game == null ? null : _cfg.Games.Profiles.FirstOrDefault(p => p.Enabled && string.Equals(p.Exe, game.ExeName, StringComparison.OrdinalIgnoreCase));

    private void StartSessionLocked()
    {
        SetState(EngineState.Starting);
        try
        {
            FF.EnsureLoaded();
            if (_currentGame == null)
            {
                // Jeu déjà au premier plan au démarrage : on le mémorise tout de suite pour éviter
                // un redémarrage inutile de la session au prochain contrôle.
                _currentGame = _games.DetectForeground();
                if (_currentGame != null) Raise(EngineEventKind.GameChanged, $"Jeu détecté : {_currentGame.Name}");
            }
            _sessionGame = _currentGame;
            // Mode « jeu » sans jeu ouvert : on attend le jeu, on ne filme jamais le bureau à la place.
            if ((ActiveProfile(_sessionGame)?.CaptureMode ?? _cfg.Capture.Mode) == CaptureMode.ActiveGame && _sessionGame == null)
            {
                SetState(EngineState.WaitingForGame);
                return;
            }
            var plan = BuildPlan(_sessionGame);
            EnsureBufferLocked();
            var session = new CaptureSession(plan, OnPacket, () => _cfg.Privacy);
            session.Failed += ex => OnSessionFailed(session, ex);
            try
            {
                var game = _sessionGame;
                var cfg = _cfg;
                session.Start(() => AudioFactory?.Invoke(cfg, game));
            }
            catch
            {
                session.Dispose();
                throw;
            }
            _buffer!.Reset(session.Streams, 0);
            _session = session;
            _restartAttempts = 0;
            SetState(EngineState.Running);
            foreach (var w in session.Warnings) Raise(EngineEventKind.Warning, w);
            if (plan.ProfileName != null) Raise(EngineEventKind.Info, $"Profil « {plan.ProfileName} » appliqué.");
        }
        catch (Exception ex)
        {
            SetState(EngineState.Error);
            Raise(EngineEventKind.Error, ex is UserFacingException u ? u.Message : $"La capture n'a pas pu démarrer : {ex.Message}");
            if (ex is not UserFacingException) Log.Error("Démarrage de la session", ex);
            ScheduleRestart();
        }
    }

    private void StopSessionLocked()
    {
        var s = _session;
        _session = null;
        if (s == null) return;
        try { s.Dispose(); } catch (Exception ex) { Log.Warn("Arrêt de la session", ex); }
        _buffer?.Clear();
    }

    private void EnsureBufferLocked()
    {
        var kind = _cfg.Buffer.Storage;
        var dir = string.IsNullOrWhiteSpace(_cfg.Buffer.DiskFolder) ? AppPaths.DefaultBufferDir : _cfg.Buffer.DiskFolder;
        if (_buffer != null && kind == _bufferKind && (kind == BufferStorage.Ram || dir == _bufferDir)) return;
        _buffer?.Dispose();
        PacketStorage storage = kind == BufferStorage.Disk ? new DiskPacketStorage(dir) : new RamPacketStorage();
        _buffer = new ReplayBuffer(storage, TimeSpan.FromSeconds(EffectiveBufferSeconds()));
        _bufferKind = kind;
        _bufferDir = dir;
    }

    private SessionPlan BuildPlan(GameInfo? game)
    {
        var cfg = _cfg;
        var profile = ActiveProfile(game);
        var video = ConfigStore.Clone(cfg).Video;
        if (profile != null)
        {
            if (profile.Fps is int f) video.Fps = f;
            if (profile.Resolution is string r) video.Resolution = r;
            if (profile.BitrateKbps is int b) { video.BitrateKbps = b; video.Preset = QualityPreset.Custom; }
            if (profile.Codec is VideoCodec c) video.Codec = c;
            if (profile.Preset is QualityPreset p) video.Preset = p;
        }
        var mode = profile?.CaptureMode ?? cfg.Capture.Mode;
        DisplayInfo? display = Displays.Find(cfg.Capture.MonitorDevice)
            ?? throw new UserFacingException("Aucun écran n'a été détecté.");
        IntPtr window = IntPtr.Zero;
        Native.RECT? crop = null;
        switch (mode)
        {
            case CaptureMode.ActiveGame when game != null:
                // Fenêtre du jeu uniquement (Windows Graphics Capture) : ce qui passe par-dessus (Discord, navigateur,
                // notifications, ZunClip) n'est jamais filmé, même après un Alt+Tab.
                var hmon = Native.MonitorFromWindow(game.Window, Native.MONITOR_DEFAULTTONEAREST);
                display = Displays.FromMonitorHandle(hmon) ?? display;
                window = game.Window;
                break;
            case CaptureMode.Window:
                window = FindWindow(cfg.Capture.WindowExe, cfg.Capture.WindowTitle);
                if (window == IntPtr.Zero)
                    Raise(EngineEventKind.Warning, $"La fenêtre « {(cfg.Capture.WindowTitle.Length > 0 ? cfg.Capture.WindowTitle : cfg.Capture.WindowExe)} » est introuvable : l'écran entier est capturé en attendant.");
                break;
            case CaptureMode.Region:
                crop = new Native.RECT(cfg.Capture.RegionX, cfg.Capture.RegionY,
                    cfg.Capture.RegionX + Math.Max(64, cfg.Capture.RegionWidth), cfg.Capture.RegionY + Math.Max(64, cfg.Capture.RegionHeight));
                break;
        }
        bool lowEnd = cfg.General.LowEndMode || _batteryLowEnd;
        return new SessionPlan
        {
            Mode = mode, Display = display, Window = window, Crop = crop, Video = video, LowEnd = lowEnd,
            Capture = cfg.Capture, Game = game, ProfileName = profile?.Name,
        };
    }

    /// <summary>Cherche une fenêtre visible par nom d'exe et/ou morceau de titre.</summary>
    public static IntPtr FindWindow(string exe, string title)
    {
        IntPtr found = IntPtr.Zero;
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h) || Native.IsCloaked(h)) return true;
            if (title.Length > 0 && !Native.GetWindowTitle(h).Contains(title, StringComparison.OrdinalIgnoreCase)) return true;
            if (exe.Length > 0)
            {
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (!string.Equals(Path.GetFileName(Native.GetProcessPath(pid) ?? ""), exe, StringComparison.OrdinalIgnoreCase)) return true;
            }
            if (exe.Length == 0 && title.Length == 0) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private void OnSessionFailed(CaptureSession s, Exception ex)
    {
        // Appelé depuis le thread vidéo : on délègue le redémarrage au thread de surveillance.
        Raise(EngineEventKind.Warning, ex is UserFacingException u ? u.Message : $"La capture s'est interrompue ({ex.Message}). Redémarrage automatique…");
        lock (_gate)
        {
            if (!ReferenceEquals(_session, s)) return;
            SetState(EngineState.Restarting);
            _nextRestartTick = Environment.TickCount64 + 1500;
        }
    }

    private void ScheduleRestart()
    {
        if (!_wantRunning) return;
        _restartAttempts++;
        long delay = Math.Min(30_000, 2000L * _restartAttempts);
        _nextRestartTick = Environment.TickCount64 + delay;
    }

    // ───────────────────────────── Paquets ─────────────────────────────

    private void OnPacket(EncodedPacket p, ReadOnlySpan<byte> data)
    {
        _buffer?.Add(p, data);
        _recording?.Enqueue(p, data);
    }

    // ───────────────────────────── Clips ─────────────────────────────

    /// <summary>
    /// Sauvegarde les <paramref name="seconds"/> dernières secondes (0 = réglage par défaut).
    /// Le buffer continue de tourner pendant l'écriture : on peut enchaîner plusieurs clips.
    /// </summary>
    public async Task<SavedMedia?> SaveClipAsync(int seconds = 0)
    {
        CaptureSession? session; ReplayBuffer? buffer;
        lock (_gate) { session = _session; buffer = _buffer; }
        if (session == null || buffer == null)
        {
            Raise(EngineEventKind.ClipFailed, "Le replay buffer n'est pas actif : activez la capture pour pouvoir sauvegarder un clip.");
            return null;
        }
        var cfg = _cfg;
        int length = seconds > 0 ? seconds : cfg.Buffer.DefaultClipSeconds > 0 ? cfg.Buffer.DefaultClipSeconds : EffectiveBufferSeconds();
        length = Math.Min(length, EffectiveBufferSeconds());
        long pressHns = HnsClock.Now - session.T0;
        int after = cfg.Buffer.SaveAfterSeconds;
        var game = _currentGame ?? _games.Foreground();
        var created = DateTime.Now;
        Raise(EngineEventKind.ClipSaving, after > 0 ? $"Clip en cours ({after} s de plus)…" : "Sauvegarde du clip…");
        try
        {
            // Petite attente pour inclure les derniers paquets audio/vidéo encore dans les encodeurs.
            await Task.Delay(TimeSpan.FromSeconds(after) + TimeSpan.FromMilliseconds(250));
            long end = pressHns + after * HnsClock.PerSecond;
            using var snap = buffer.Snapshot(TimeSpan.FromSeconds(length + after), end);
            if (snap == null || snap.Packets[0].Count == 0)
                throw new UserFacingException("Le buffer est encore vide : attendez quelques secondes après le démarrage de la capture.");
            return await Task.Run(() => WriteClip(snap, cfg, game, created));
        }
        catch (Exception ex)
        {
            Raise(EngineEventKind.ClipFailed, ex is UserFacingException u ? u.Message : $"Le clip n'a pas pu être sauvegardé : {ex.Message}");
            if (ex is not UserFacingException) Log.Error("Sauvegarde du clip", ex);
            return null;
        }
    }

    private SavedMedia WriteClip(ClipSnapshot snap, AppConfig cfg, GameInfo? game, DateTime created)
    {
        string gameName = game?.Name ?? "Bureau";
        var duration = snap.Duration;
        long estimate = snap.Packets.Sum(l => l.Sum(p => (long)p.Data!.Length));
        var mkv = ClipNaming.BuildPath(cfg.Library, gameName, created, "clip", duration, ".mkv");
        CheckDiskSpace(mkv, estimate * 2);
        var tmp = mkv + ".part";
        var markers = MarkersBetween(snap.StartHns, snap.EndHns);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        MediaWriter.WriteSnapshot(tmp, snap, new Dictionary<string, string> { ["game"] = gameName, ["creation_time"] = created.ToUniversalTime().ToString("o") });
        File.Move(tmp, mkv);
        string final = mkv;
        if (cfg.Video.AutoConvertToMp4)
        {
            var mp4 = Path.ChangeExtension(mkv, ".mp4");
            if (FfmpegProcess.RemuxAsync(mkv, mp4).GetAwaiter().GetResult())
            {
                final = mp4;
                if (!cfg.Video.KeepMkvAfterConvert) try { File.Delete(mkv); } catch { }
            }
            else Raise(EngineEventKind.Warning, "La conversion en MP4 a échoué : le clip est conservé en MKV.");
        }
        var media = new SavedMedia(final, "clip", gameName, game?.ExeName ?? "", duration, new FileInfo(final).Length, created, markers);
        Log.Info($"Clip écrit en {sw.ElapsedMilliseconds} ms : {final} ({duration.TotalSeconds:0.0} s, {media.SizeBytes / 1048576.0:0.0} Mo)");
        Raise(EngineEventKind.ClipSaved, $"Clip sauvegardé ({duration.TotalSeconds:0} s)", media);
        return media;
    }

    private List<double> MarkersBetween(long start, long end)
    {
        lock (_markers) return _markers.Where(m => m >= start && m <= end).Select(m => (m - start) / (double)HnsClock.PerSecond).ToList();
    }

    private static void CheckDiskSpace(string path, long needed)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (root == null) return;
            var free = new DriveInfo(root).AvailableFreeSpace;
            if (free < needed + 64L * 1024 * 1024)
                throw new UserFacingException($"Plus assez d'espace sur le disque {root} ({free / 1048576} Mo libres). Libérez de la place ou changez le dossier des clips.");
        }
        catch (UserFacingException) { throw; }
        catch { /* lecteur réseau, etc. : on tente quand même */ }
    }

    // ───────────────────────────── Enregistrement long ─────────────────────────────

    public void ToggleRecording()
    {
        if (IsRecording) StopRecording(); else StartRecording();
    }

    public void StartRecording()
    {
        lock (_gate)
        {
            if (_recording != null) return;
            if (_session == null) { _wantRunning = true; StartSessionLocked(); }
            if (_session == null) { Raise(EngineEventKind.Error, "Impossible de démarrer l'enregistrement : la capture ne fonctionne pas."); return; }
            var game = _currentGame ?? _games.Foreground();
            var path = ClipNaming.BuildPath(_cfg.Library, game?.Name ?? "Bureau", DateTime.Now, "enregistrement", TimeSpan.Zero, ".mkv");
            CheckDiskSpace(path, 1L << 30);
            var rec = new LiveRecording(path, _session.Streams, game?.Name ?? "Bureau");
            rec.Failed += ex =>
            {
                Raise(EngineEventKind.Error, ex is UserFacingException u ? u.Message : $"L'enregistrement s'est arrêté : {ex.Message}");
                Task.Run(StopRecording);
            };
            _recording = rec;
            _session.RequestKeyframe();
            Raise(EngineEventKind.RecordingStarted, "Enregistrement démarré");
        }
    }

    public void StopRecording()
    {
        LiveRecording? rec;
        AppConfig cfg;
        lock (_gate) { rec = _recording; _recording = null; cfg = _cfg; }
        if (rec == null) return;
        Task.Run(async () =>
        {
            try
            {
                rec.Stop();
                var markers = MarkersBetween(rec.StartHns, rec.StartHns + rec.Elapsed.Ticks);
                string final = rec.Path;
                if (cfg.Video.AutoConvertToMp4 && File.Exists(rec.Path))
                {
                    var mp4 = Path.ChangeExtension(rec.Path, ".mp4");
                    if (await FfmpegProcess.RemuxAsync(rec.Path, mp4))
                    {
                        final = mp4;
                        if (!cfg.Video.KeepMkvAfterConvert) try { File.Delete(rec.Path); } catch { }
                    }
                }
                var media = new SavedMedia(final, "enregistrement", rec.Game, "", rec.Elapsed,
                    File.Exists(final) ? new FileInfo(final).Length : 0, rec.StartedAt, markers);
                Raise(EngineEventKind.RecordingStopped, $"Enregistrement terminé ({rec.Elapsed:hh\\:mm\\:ss})", media);
            }
            catch (Exception ex) { Raise(EngineEventKind.Error, $"Fin d'enregistrement : {ex.Message}"); }
            finally { rec.Dispose(); }
        });
    }

    private void StopRecordingLocked()
    {
        if (_recording == null) return;
        Monitor.Exit(_gate);
        try { StopRecording(); } finally { Monitor.Enter(_gate); }
    }

    // ───────────────────────────── Marqueurs, micro ─────────────────────────────

    public void AddMarker()
    {
        var s = _session;
        if (s == null) { Raise(EngineEventKind.Warning, "Marqueur ignoré : la capture n'est pas active."); return; }
        long t = HnsClock.Now - s.T0;
        lock (_markers)
        {
            _markers.Add(t);
            _markers.RemoveAll(m => t - m > 6 * 3600 * HnsClock.PerSecond);
        }
        Raise(EngineEventKind.MarkerAdded, IsRecording ? $"Marqueur posé à {_recording!.Elapsed:hh\\:mm\\:ss}" : "Marqueur posé");
    }

    // ───────────────────────────── Captures d'écran ─────────────────────────────

    public async Task<SavedMedia?> TakeScreenshotAsync()
    {
        CaptureSession? s;
        lock (_gate) s = _session;
        var cfg = _cfg;
        var game = _currentGame ?? _games.Foreground();
        try
        {
            if (s == null) throw new UserFacingException("La capture n'est pas active : impossible de prendre une capture d'écran.");
            var created = DateTime.Now;
            string ext = cfg.Library.ScreenshotFormat.Equals("jpg", StringComparison.OrdinalIgnoreCase) ? ".jpg" : ".png";
            var path = ClipNaming.BuildPath(cfg.Library, game?.Name ?? "Bureau", created, "capture", TimeSpan.Zero, ext);
            await Screenshot.SaveAsync(s, path, cfg.Library.JpegQuality, cfg.Privacy);
            var media = new SavedMedia(path, "capture", game?.Name ?? "Bureau", game?.ExeName ?? "", TimeSpan.Zero, new FileInfo(path).Length, created, Array.Empty<double>());
            Raise(EngineEventKind.ScreenshotSaved, "Capture d'écran enregistrée", media);
            return media;
        }
        catch (Exception ex)
        {
            Raise(EngineEventKind.Error, ex is UserFacingException u ? u.Message : $"Capture d'écran impossible : {ex.Message}");
            return null;
        }
    }

    // ───────────────────────────── Pause (veille, verrouillage) ─────────────────────────────

    public void Pause(string reason)
    {
        lock (_gate)
        {
            if (_session == null || _recording != null) return;
            StopSessionLocked();
            SetState(EngineState.Paused);
            Log.Info($"Pause : {reason}");
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (!_wantRunning || _session != null) return;
            StartSessionLocked();
        }
    }

    // ───────────────────────────── Surveillance ─────────────────────────────

    private void HousekeepingLoop()
    {
        long lastGameCheck = 0, lastPower = 0, lastDisk = 0;
        bool diskWarned = false;
        while (!_disposed)
        {
            Thread.Sleep(500);
            long now = Environment.TickCount64;
            try
            {
                // Redémarrage automatique après erreur
                if (_wantRunning && _nextRestartTick != 0 && now >= _nextRestartTick)
                {
                    _nextRestartTick = 0;
                    lock (_gate)
                    {
                        if (State is EngineState.Restarting or EngineState.Error && _recording == null)
                        {
                            StopSessionLocked();
                            StartSessionLocked();
                        }
                    }
                }

                if (_gameCheckRequested || now - lastGameCheck >= 5000) { _gameCheckRequested = false; lastGameCheck = now; CheckGame(); }
                if (now - lastPower >= 15000) { lastPower = now; CheckPower(); }
                if (now - lastDisk >= 30000)
                {
                    lastDisk = now;
                    var root = Path.GetPathRoot(_cfg.Library.RootFolder);
                    if (!string.IsNullOrEmpty(root) && Directory.Exists(root))
                    {
                        double freeGb = new DriveInfo(root).AvailableFreeSpace / 1073741824.0;
                        if (freeGb < _cfg.Library.LowDiskWarningGb && !diskWarned)
                        {
                            diskWarned = true;
                            Raise(EngineEventKind.Warning, $"Il ne reste que {freeGb:0.0} Go sur le disque {root}. Pensez à faire de la place pour vos clips.");
                        }
                        if (freeGb < 1 && _recording != null)
                        {
                            Raise(EngineEventKind.Error, "Disque presque plein : l'enregistrement est arrêté proprement pour ne pas corrompre le fichier.");
                            StopRecording();
                        }
                        if (freeGb >= _cfg.Library.LowDiskWarningGb) diskWarned = false;
                    }
                }
                UpdateCpu();
            }
            catch (Exception ex) { Log.Warn("Surveillance", ex); }
        }
    }

    private void CheckGame()
    {
        var game = _games.DetectForeground();
        var prev = _currentGame;
        // On ne « perd » le jeu que s'il est réellement fermé (pas un simple alt-tab).
        if (game == null && prev != null && IsProcessAlive(prev.ProcessId)) return;
        if (game?.ExeName == prev?.ExeName) { _currentGame = game ?? prev; return; }
        _currentGame = game;
        if (game != null) Raise(EngineEventKind.GameChanged, $"Jeu détecté : {game.Name}");
        else if (prev != null) Raise(EngineEventKind.GameChanged, $"{prev.Name} est fermé");

        var cfg = _cfg.Games;
        // Mode « jeu » : le jeu arrive → la capture démarre ; le jeu est fermé → retour en attente (sans enregistrement en cours).
        if (State == EngineState.WaitingForGame && game != null && _wantRunning)
        {
            lock (_gate) { if (_session == null && _wantRunning) StartSessionLocked(); }
            return;
        }
        if (game == null && prev != null && _session != null && _recording == null && _cfg.Capture.Mode == CaptureMode.ActiveGame)
        {
            lock (_gate)
            {
                if (_session == null || _recording != null) return;
                StopSessionLocked();
                SetState(EngineState.WaitingForGame);
            }
            return;
        }
        if (game != null && cfg.AutoStartBufferOnGame && _session == null)
        {
            _autoStartedForGame = true;
            Start();
            return;
        }
        if (game == null && prev != null && cfg.AutoStopBufferOnExit && _autoStartedForGame && _recording == null)
        {
            _autoStartedForGame = false;
            Stop();
            return;
        }
        // Profil de jeu ou capture « jeu actif » : la session doit être reconfigurée.
        bool profileChange = ActiveProfile(game) != ActiveProfile(_sessionGame);
        bool followGame = _cfg.Capture.Mode == CaptureMode.ActiveGame && game != null;
        if (_session != null && _recording == null && (profileChange || followGame || AudioFollowsGame()))
        {
            lock (_gate)
            {
                if (_session == null || _recording != null) return;
                SetState(EngineState.Restarting);
                StopSessionLocked();
                StartSessionLocked();
            }
        }
    }

    private bool AudioFollowsGame() => _cfg.Audio.Sources.Any(s => s.Enabled && s.Kind == AudioSourceKind.ActiveGame && !s.UsesOutputDevice);

    private static bool IsProcessAlive(uint pid)
    {
        var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return false;
        Native.CloseHandle(h);
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); return !p.HasExited; } catch { return false; }
    }

    private void CheckPower()
    {
        bool battery = Native.IsOnBattery();
        var mode = _cfg.General.OnBattery;
        if (battery && mode == BatteryBehavior.Pause && !_batteryPaused && _session != null && _recording == null)
        {
            _batteryPaused = true;
            Pause("PC sur batterie");
            Raise(EngineEventKind.Info, "PC sur batterie : la capture est en pause (réglable dans Paramètres › Général).");
        }
        else if (!battery && _batteryPaused)
        {
            _batteryPaused = false;
            Resume();
        }
        bool wantLow = battery && mode == BatteryBehavior.ReduceQuality;
        if (wantLow != _batteryLowEnd)
        {
            _batteryLowEnd = wantLow;
            if (_session != null && _recording == null)
            {
                lock (_gate) { StopSessionLocked(); StartSessionLocked(); }
                Raise(EngineEventKind.Info, wantLow ? "PC sur batterie : qualité réduite pour économiser l'énergie." : "Secteur rebranché : qualité normale rétablie.");
            }
        }
    }

    private void UpdateCpu()
    {
        long now = Environment.TickCount64;
        if (now - _lastCpuTick < 1000) return;
        _self.Refresh();
        var cpu = _self.TotalProcessorTime;
        if (_lastCpuTick != 0)
            _cpuPercent = (cpu - _lastCpu).TotalMilliseconds / (now - _lastCpuTick) / Environment.ProcessorCount * 100;
        _lastCpu = cpu;
        _lastCpuTick = now;
    }

    public EngineStats GetStats()
    {
        var s = _session;
        var b = _buffer;
        var r = _recording;
        var vp = s?.VideoEncoder?.Params;
        return new EngineStats(
            State, s?.Source?.Description ?? "", s?.VideoEncoder?.Encoder.Label ?? "", vp?.Width ?? 0, vp?.Height ?? 0, vp?.Fps ?? 0,
            s?.Source?.MeasuredFps ?? 0, s?.AvgFrameMs ?? 0, s?.FramesEncoded ?? 0, s?.FramesDuplicated ?? 0, s?.FramesSkipped ?? 0,
            b?.Available ?? TimeSpan.Zero, TimeSpan.FromSeconds(EffectiveBufferSeconds()), b?.Storage.BytesInUse ?? 0,
            _bufferKind == BufferStorage.Disk ? "disque" : "RAM",
            r != null, r?.Elapsed ?? TimeSpan.Zero, r?.BytesWritten ?? 0, _currentGame?.Name, Math.Max(0, (s?.Streams.Count ?? 1) - 1),
            _cpuPercent, Environment.WorkingSet);
    }

    /// <summary>Estimation de la mémoire (ou du disque) occupée par le buffer avec les réglages actuels.</summary>
    public static long EstimateBufferBytes(AppConfig cfg, int width, int height)
    {
        var p = CaptureSession.BuildParams(cfg.Video, width, height, cfg.Video.Fps, cfg.Video.Codec, cfg.General.LowEndMode);
        long videoKbps = p.RateControl == RateControl.Cqp ? p.BitrateKbps * 2 : p.BitrateKbps * 11 / 10;
        int tracks = cfg.Audio.Sources.Count(s => s.Enabled) + (cfg.Audio.MixTrack ? 1 : 0);
        long audioKbps = cfg.Audio.Codec == AudioCodec.Flac ? 900L * tracks : (long)cfg.Audio.BitrateKbps * tracks;
        return (videoKbps + audioKbps) * 1000 / 8 * (cfg.Buffer.DurationSeconds + cfg.Video.GopSeconds);
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
        _buffer?.Dispose();
        _housekeeping.Join(2000);
        _games.Dispose();
    }
}
