using System.Diagnostics;
using ZunClip.Core.Config;
using ZunClip.Core.Encoders;
using ZunClip.Core.Hotkeys;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;
using ZunClip.Core.Recording;
using ZunClip.Core.Video;

// Outil console de ZunClip : diagnostic, tests de capture, et pilotage de l'application.
//   zunclip-cli info                      matériel, écrans, encodeurs
//   zunclip-cli test-clip [options]       capture N secondes puis sauvegarde un clip (test automatique)
//   zunclip-cli run                       capture avec raccourcis (Alt+F10…) jusqu'à Ctrl+C
//   zunclip-cli save | record | screenshot | marker   commande envoyée à l'application en cours

Console.OutputEncoding = System.Text.Encoding.UTF8;
AppPaths.EnsureCreated();
Log.Init(AppPaths.LogDir);
Log.MinimumLevel = args.Contains("--debug") ? LogLevel.Debug : LogLevel.Info;
Log.EntryWritten += (lvl, msg) => { if (lvl >= LogLevel.Warn || args.Contains("--verbose")) Console.WriteLine($"  [{lvl}] {msg}"); };

string cmd = args.Length > 0 ? args[0] : "help";
string Opt(string name, string def) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : def; }

try
{
    switch (cmd)
    {
        case "info": return Info();
        case "audio-devices": return AudioDevicesCmd();
        case "jeux": return GamesCmd(args);
        case "test-clip": return await TestClip();
        case "run": return Run();
        case "crash-test": return await CrashTest();
        case "recover": { var r = await Recovery.RecoverAllAsync(true); foreach (var x in r) Console.WriteLine($"Récupéré : {x.Path} ({x.Duration:0.0} s)"); return r.Count > 0 ? 0 : 3; }
        case "stress": return await Stress();
        case "pipe": return await ZunClip.Core.Api.CommandPipe.SendAsync(string.Join(' ', args.Skip(1)), 60000) ? 0 : 2;
        case "save": case "record": case "screenshot": case "marker": case "mic": case "buffer":
            return await ZunClip.Core.Api.CommandPipe.SendAsync(cmd + (args.Length > 1 ? " " + args[1] : "")) ? 0 : 2;
        default:
            Console.WriteLine("Commandes : info | test-clip | run | save [secondes] | record | screenshot | marker | mic | buffer");
            return 0;
    }
}
catch (UserFacingException ex)
{
    Console.WriteLine("ERREUR : " + ex.Message);
    if (ex.TechnicalDetail != null) Console.WriteLine("  détail : " + ex.TechnicalDetail);
    return 1;
}
finally { Log.Flush(); }

// Simule un plantage pendant un enregistrement long (arrêt brutal du processus, sans fermeture des fichiers).
async Task<int> CrashTest()
{
    var cfg = TestConfig();
    var engine = new RecorderEngine(cfg);
    if (args.Contains("--audio")) engine.AudioFactory = (c, g) => ZunClip.Core.Audio.AudioEngine.Create(c, g);
    engine.Start();
    await Task.Delay(1500);
    engine.StartRecording();
    int secs = int.Parse(Opt("--seconds", "8"));
    await Task.Delay(secs * 1000);
    Console.WriteLine($"Plantage simulé après {secs} s d'enregistrement");
    Log.Flush();
    Environment.FailFast("Test de plantage volontaire (crash-test)");
    return 0;
}

// Session longue : sauvegardes répétées, réouvertures audio forcées, suivi mémoire et images perdues.
async Task<int> Stress()
{
    var cfg = TestConfig();
    int minutes = int.Parse(Opt("--minutes", "10"));
    int saveEvery = int.Parse(Opt("--save-every", "60"));
    int reopenEvery = int.Parse(Opt("--reopen-every", "45"));
    using var engine = new RecorderEngine(cfg);
    if (args.Contains("--audio")) engine.AudioFactory = (c, g) => ZunClip.Core.Audio.AudioEngine.Create(c, g);
    int saved = 0, failed = 0;
    engine.Event += e => { if (e.Kind == EngineEventKind.ClipSaved) saved++; if (e.Kind is EngineEventKind.ClipFailed or EngineEventKind.Error) { failed++; Console.WriteLine("  ! " + e.Message); } };
    engine.Start();
    var sw = Stopwatch.StartNew();
    long startMem = 0;
    var memSamples = new List<(double Min, long Mb)>();
    double nextSave = saveEvery, nextReopen = reopenEvery, nextSample = 30;
    if (args.Contains("--record")) { await Task.Delay(2000); engine.StartRecording(); }
    while (sw.Elapsed.TotalMinutes < minutes)
    {
        await Task.Delay(1000);
        double t = sw.Elapsed.TotalSeconds;
        if (t >= nextSave) { nextSave += saveEvery; _ = engine.SaveClipAsync(20); }
        if (t >= nextReopen && args.Contains("--audio")) { nextReopen += reopenEvery; ZunClip.Core.Audio.AudioEngine.Current?.ReopenAll(); }
        if (t >= nextSample)
        {
            nextSample += 30;
            GC.Collect();
            var st = engine.GetStats();
            long mb = st.ProcessMemoryBytes / 1048576;
            if (startMem == 0) startMem = mb;
            memSamples.Add((t / 60, mb));
            Console.WriteLine($"  {t / 60:0.0} min : RAM {mb} Mo, CPU {st.ProcessCpuPercent:0.0} %, images {st.FramesEncoded} (sautées {st.FramesSkipped}), buffer {st.BufferAvailable.TotalSeconds:0} s / {st.BufferBytes / 1048576} Mo, clips {saved}, erreurs {failed}");
        }
    }
    if (engine.IsRecording) { engine.StopRecording(); await Task.Delay(5000); }
    var a = ZunClip.Core.Audio.AudioEngine.Current;
    if (a != null) Console.WriteLine(a.Diagnostics());
    // Tendance mémoire : pente en Mo/min sur la seconde moitié (après remplissage du buffer)
    var half = memSamples.Skip(memSamples.Count / 2).ToList();
    double slope = half.Count > 1 ? (half[^1].Mb - half[0].Mb) / Math.Max(0.1, half[^1].Min - half[0].Min) : 0;
    Console.WriteLine($"Bilan : {saved} clips, {failed} erreurs, mémoire {startMem} → {memSamples.LastOrDefault().Mb} Mo, pente seconde moitié {slope:0.0} Mo/min");
    return failed == 0 ? 0 : 1;
}

// Jeux trouvés dans les launchers ; --discord télécharge aussi la base Discord ; --exe <chemin> teste un exécutable
int GamesCmd(string[] a)
{
    var lib = new ZunClip.Core.Games.GameLibraries();
    var sw = Stopwatch.StartNew();
    lib.Rescan();
    Console.WriteLine($"Lecture des launchers : {sw.ElapsedMilliseconds} ms");
    foreach (var g in lib.Games.GroupBy(x => x.Launcher))
    {
        Console.WriteLine($"\n{g.Key} : {g.Count()} jeu(x)");
        foreach (var x in g.Take(12)) Console.WriteLine($"   {(x.Name.Length > 0 ? x.Name : Path.GetFileName(x.Exe))}{(x.Icon != null ? "  [icône]" : "")}{(x.Cover != null ? " [jaquette]" : "")}");
        if (g.Count() > 12) Console.WriteLine($"   … et {g.Count() - 12} autres");
    }
    var db = new ZunClip.Core.Games.DiscordGameDb();
    db.LoadCache();
    if (a.Contains("--discord")) db.RefreshAsync().GetAwaiter().GetResult();
    Console.WriteLine($"\nBase Discord : {db.Count} jeux{(db.Updated != null ? $", du {db.Updated:g}" : "")}{(db.LastError != null ? $" (erreur : {db.LastError})" : "")}");
    var exe = Opt("--exe", "");
    if (exe.Length > 0)
    {
        Console.WriteLine($"\n{exe}");
        Console.WriteLine($"   launcher : {lib.Find(exe)?.Name ?? "-"} ({lib.Find(exe)?.Launcher ?? "-"})");
        Console.WriteLine($"   Discord  : {db.Find(exe) ?? "-"}");
        Console.WriteLine($"   moteur   : {ZunClip.Core.Games.GameSignals.Engine(exe) ?? "-"}");
    }
    return 0;
}

int AudioDevicesCmd()
{
    Console.WriteLine($"Capture par application : {(ZunClip.Core.Audio.AudioDevices.ProcessLoopbackSupported ? "oui" : "non (Windows trop ancien)")}");
    foreach (bool input in new[] { false, true })
    {
        Console.WriteLine(input ? "\nEntrées (micros) :" : "\nSorties :");
        foreach (var d in ZunClip.Core.Audio.AudioDevices.List(input))
            Console.WriteLine($"  {(d.IsDefault ? "*" : " ")}{(d.IsDefaultCommunications ? "c" : " ")} {d.Name} — {d.Format} — volume Windows {d.VolumeDb:0.0} dB");
    }
    return 0;
}

int Info()
{
    Console.WriteLine($"Windows {Environment.OSVersion.Version} — {Environment.ProcessorCount} threads — .NET {Environment.Version}");
    Console.WriteLine("\nCartes graphiques :");
    foreach (var a in Displays.GetAdapters()) Console.WriteLine($"  [{a.Index}] {a.Name} ({a.Vendor}, {a.DedicatedMemoryMb} Mo){(a.IsSoftware ? " logiciel" : "")}");
    Console.WriteLine("\nÉcrans :");
    foreach (var d in Displays.GetDisplays()) Console.WriteLine($"  {d.DeviceName} {d.Label} {(d.IsPrimary ? "(principal)" : "")} sur {d.AdapterName} blanc SDR {d.SdrWhiteNits:0} nits");
    FF.EnsureLoaded();
    using var gpu = GraphicsDevice.Create();
    Console.WriteLine($"\nEncodeurs fonctionnels sur {gpu.Info.Name} :");
    foreach (var e in EncoderCatalog.GetAvailable(gpu)) Console.WriteLine($"  {e.Name,-12} {e.Label}");
    Console.WriteLine($"\nWGC pris en charge : {WgcFrameSource.IsSupported}");
    return 0;
}

AppConfig TestConfig()
{
    var cfg = new AppConfig();
    cfg.Library.RootFolder = Opt("--out", Path.Combine(Path.GetTempPath(), "zunclip-tests"));
    cfg.Video.Fps = int.Parse(Opt("--fps", "60"));
    cfg.Video.Resolution = Opt("--res", "native");
    cfg.Video.Codec = Enum.Parse<VideoCodec>(Opt("--codec", "H264"), true);
    cfg.Video.Encoder = Opt("--encoder", "auto");
    cfg.Video.Preset = Enum.Parse<QualityPreset>(Opt("--preset", "Balanced"), true);
    cfg.Video.AutoConvertToMp4 = Opt("--mp4", "1") == "1";
    cfg.Buffer.Storage = Enum.Parse<BufferStorage>(Opt("--storage", "Ram"), true);
    cfg.Buffer.DurationSeconds = int.Parse(Opt("--buffer", "60"));
    cfg.Buffer.SaveAfterSeconds = int.Parse(Opt("--after", "0"));
    cfg.Capture.Method = Enum.Parse<CaptureMethod>(Opt("--method", "Auto"), true);
    cfg.Capture.MonitorDevice = Opt("--monitor", "");
    cfg.Privacy.HiddenWindows = Opt("--hide", "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
    if (Opt("--mode", "") is { Length: > 0 } m) cfg.Capture.Mode = Enum.Parse<CaptureMode>(m, true);
    cfg.Capture.WindowTitle = Opt("--window", "");
    cfg.General.LowEndMode = args.Contains("--lowend");
    cfg.Audio.Codec = Enum.Parse<AudioCodec>(Opt("--acodec", "Aac"), true);
    if (args.Contains("--system")) cfg.Audio.Sources.First(x => x.Kind == AudioSourceKind.SystemExceptSelf).Enabled = true;
    if (args.Contains("--output")) cfg.Audio.Sources.Add(new AudioSourceConfig { Id = "sortie", Name = "Sortie par défaut", Kind = AudioSourceKind.OutputDevice, InMix = false });
    if (Opt("--app", "") is { Length: > 0 } app)
        cfg.Audio.Sources.Add(new AudioSourceConfig { Id = "app", Name = "Application test", Kind = AudioSourceKind.Application, ProcessNames = app, InMix = false });
    if (Opt("--mic-filters", "") is { Length: > 0 } mf)
        foreach (var mic in cfg.Audio.Sources.Where(x => x.Kind == AudioSourceKind.InputDevice))
        { mic.NoiseSuppression = mf.Contains('n'); mic.NoiseGate = mf.Contains('g'); mic.Compressor = mf.Contains('c'); }
    ConfigStore.Normalize(cfg);
    return cfg;
}

async Task<int> TestClip()
{
    var cfg = TestConfig();
    int wait = int.Parse(Opt("--wait", "8"));
    int seconds = int.Parse(Opt("--seconds", "5"));
    int clips = int.Parse(Opt("--clips", "1"));
    using var engine = new RecorderEngine(cfg);
    if (args.Contains("--audio")) engine.AudioFactory = (c, g) => ZunClip.Core.Audio.AudioEngine.Create(c, g);
    engine.Event += e => Console.WriteLine($"  > {e.Kind}: {e.Message}{(e.Media != null ? " → " + e.Media.Path : "")}");
    engine.Start();
    if (engine.State != EngineState.Running) return 1;
    var sw = Stopwatch.StartNew();
    while (sw.Elapsed.TotalSeconds < wait)
    {
        await Task.Delay(1000);
        var s = engine.GetStats();
        var ae = ZunClip.Core.Audio.AudioEngine.Current;
        if (ae != null) Console.WriteLine("    audio : " + string.Join(" | ", ae.GetLevels().Select(l => $"{l.Name} {l.PeakDb:0}dB{(l.Active ? "" : " (inactif)")}{(l.Status != "" ? " " + l.Status : "")}")));
        Console.WriteLine($"  t={sw.Elapsed.TotalSeconds:0}s capture {s.CaptureFps:0} i/s, encodées {s.FramesEncoded} (dupliquées {s.FramesDuplicated}, sautées {s.FramesSkipped}), {s.AvgFrameMs:0.00} ms/image, buffer {s.BufferAvailable.TotalSeconds:0.0}s {s.BufferBytes / 1048576.0:0.0} Mo, CPU {s.ProcessCpuPercent:0.0}% RAM {s.ProcessMemoryBytes / 1048576} Mo");
    }
    if (ZunClip.Core.Audio.AudioEngine.Current is { } aed) Console.WriteLine("  Diagnostic audio :" + Environment.NewLine + aed.Diagnostics());
    var results = new List<SavedMedia?>();
    if (args.Contains("--record"))
    {
        engine.StartRecording();
        await Task.Delay(int.Parse(Opt("--record-seconds", "5")) * 1000);
        engine.AddMarker();
        await Task.Delay(1000);
        engine.StopRecording();
        await Task.Delay(3000);
    }
    var tasks = Enumerable.Range(0, clips).Select(async i => { await Task.Delay(i * 300); return await engine.SaveClipAsync(seconds); }).ToList();
    results.AddRange(await Task.WhenAll(tasks));
    if (args.Contains("--screenshot")) results.Add(await engine.TakeScreenshotAsync());
    engine.Stop();
    foreach (var r in results.Where(r => r != null))
    {
        Console.WriteLine($"\nFichier : {r!.Path} ({r.SizeBytes / 1048576.0:0.00} Mo, {r.Duration.TotalSeconds:0.00} s)");
        var probe = await FfmpegProcess.RunAsync(new[] { "-v", "error", "-show_entries", "stream=index,codec_name,width,height,r_frame_rate,sample_rate,channels:stream_tags=title:format=duration", "-of", "compact", r.Path }, exe: "ffprobe");
        Console.WriteLine(probe.StdOut.Trim());
    }
    return results.All(r => r != null) ? 0 : 1;
}

int Run()
{
    var cfg = ConfigStore.Load();
    using var engine = new RecorderEngine(cfg);
    engine.AudioFactory = (c, g) => ZunClip.Core.Audio.AudioEngine.Create(c, g);
    engine.Event += e => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {e.Message}{(e.Media != null ? " → " + e.Media.Path : "")}");
    using var hk = new HotkeyManager();
    foreach (var c in hk.Apply(cfg.Hotkeys, Array.Empty<string>())) Console.WriteLine("Raccourci : " + c);
    hk.Pressed += b =>
    {
        switch (b.Action)
        {
            case HotkeyAction.SaveClip: _ = engine.SaveClipAsync(b.Seconds); break;
            case HotkeyAction.ToggleRecording: engine.ToggleRecording(); break;
            case HotkeyAction.Screenshot: _ = engine.TakeScreenshotAsync(); break;
            case HotkeyAction.Marker: engine.AddMarker(); break;
        }
    };
    engine.Start();
    Console.WriteLine($"Capture active. Raccourcis : {string.Join(", ", cfg.Hotkeys.Where(h => h.Enabled).Select(h => $"{h.Keys} = {HotkeyManager.ActionLabel(h.Action)}"))}. Ctrl+C pour quitter.");
    var quit = new ManualResetEventSlim();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; quit.Set(); };
    while (!quit.Wait(10000))
    {
        var s = engine.GetStats();
        Console.WriteLine($"  {s.Width}x{s.Height}@{s.Fps} {s.Encoder} — buffer {s.BufferAvailable.TotalSeconds:0}s ({s.BufferBytes / 1048576} Mo) — CPU {s.ProcessCpuPercent:0.0}% — {s.Game ?? "pas de jeu"}");
    }
    return 0;
}
