using System.Collections.Specialized;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ZunClip.Core.Audio;
using ZunClip.Core.Config;
using ZunClip.Core.Export;
using ZunClip.Core.Games;
using ZunClip.Core.Hotkeys;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Library;
using ZunClip.Core.Media;
using ZunClip.Core.Share;
using ZunClip.Core.Video;

namespace ZunClip.App;

/// <summary>
/// Pont entre l'interface et le moteur : l'interface envoie { id, cmd, args }, reçoit { id, ok, result | error }.
/// Chaque commande s'exécute hors du thread de l'interface ; les erreurs sont renvoyées en français.
/// </summary>
public sealed class Bridge
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private readonly AppHost _host;
    private readonly MainForm _form;
    private CancellationTokenSource? _captureCts;

    public Bridge(AppHost host, MainForm form) { _host = host; _form = form; }

    public void Handle(string json)
    {
        JsonNode? msg;
        try { msg = JsonNode.Parse(json); } catch { return; }
        var id = msg?["id"]?.GetValue<int>() ?? 0;
        var cmd = msg?["cmd"]?.GetValue<string>() ?? "";
        var args = msg?["args"] as JsonObject ?? new JsonObject();
        Task.Run(async () =>
        {
            try
            {
                var result = await Dispatch(cmd, args);
                _form.Post(new { id, ok = true, result });
            }
            catch (UserFacingException ex)
            {
                _form.Post(new { id, ok = false, error = ex.Message });
            }
            catch (Exception ex)
            {
                Log.Error($"Commande « {cmd} »", ex);
                _form.Post(new { id, ok = false, error = "Une erreur inattendue est survenue. Le détail est dans les journaux." });
            }
        });
    }

    private static T Arg<T>(JsonObject a, string name, T def = default!)
    {
        var n = a[name];
        if (n == null) return def;
        try { return n.Deserialize<T>(JsonOptions) ?? def; } catch { return def; }
    }

    private LibraryStore Lib => _host.Library;
    private string Root => _host.Config.Library.RootFolder;

    private async Task<object?> Dispatch(string cmd, JsonObject a)
    {
        switch (cmd)
        {
            // ── État général ──
            case "etat": return State();
            case "config.definir":
            {
                var cfg = a["config"].Deserialize<AppConfig>(ConfigStore.Json) ?? throw new UserFacingException("Réglages invalides.");
                bool rootChanged = !string.Equals(cfg.Library.RootFolder, _host.Config.Library.RootFolder, StringComparison.OrdinalIgnoreCase);
                bool themeChanged = cfg.Ui.Theme != _host.Config.Ui.Theme;
                var conflicts = _host.SetConfig(cfg);
                if (rootChanged) _form.BeginInvoke(_form.MapLibrary);
                if (themeChanged) _form.BeginInvoke(() => _form.ApplyTitleBarColors(cfg.Ui.Theme));
                return new { conflicts, config = _host.Config };
            }
            case "maj.etat": return _host.Updates.Dto();
            case "maj.verifier":
            {
                if (!_host.Updates.Available)
                    throw new UserFacingException("Les mises à jour automatiques fonctionnent avec la version installée par ZunClip-Setup.exe.");
                await _host.Updates.CheckAsync();
                return _host.Updates.Dto();
            }
            case "maj.installer":
            {
                if (_host.Engine.IsRecording) throw new UserFacingException("Arrêtez l'enregistrement avant de faire la mise à jour.");
                if (!_host.Updates.Pending) throw new UserFacingException("Aucune mise à jour n'est prête.");
                _form.BeginInvoke(() => Program.Quit(restartForUpdate: true));
                return true;
            }
            case "config.exporter":
            {
                var path = await Ui(() => Dialogs.SaveFile(_form, "Exporter les réglages", "zunclip-reglages.json", "Réglages (*.json)|*.json"));
                if (path == null) return null;
                ConfigStore.Export(_host.Config, path);
                return path;
            }
            case "config.importer":
            {
                var path = await Ui(() => Dialogs.OpenFile(_form, "Importer des réglages", "Réglages (*.json)|*.json"));
                if (path == null) return null;
                var cfg = ConfigStore.Import(path, _host.Config);
                _host.SetConfig(cfg);
                return _host.Config;
            }
            case "config.defaut":
            {
                var cfg = new AppConfig { Ui = { FirstRunDone = true } };
                cfg.Library.RootFolder = _host.Config.Library.RootFolder;
                _host.SetConfig(cfg);
                return _host.Config;
            }

            // ── Moteur ──
            case "moteur.demarrer": _host.Engine.Start(); return true;
            case "moteur.arreter": _host.Engine.Stop(); return true;
            case "moteur.clip": { var m = await _host.SaveClip(Arg(a, "secondes", 0)); return m?.Path; }
            case "moteur.enregistrement": _host.Engine.ToggleRecording(); return _host.Engine.IsRecording;
            case "moteur.capture": { var m = await _host.Engine.TakeScreenshotAsync(); return m?.Path; }
            case "moteur.marqueur": _host.Engine.AddMarker(); return true;
            case "moteur.micro": return AudioEngine.ToggleMic();
            case "audio.vumetres": _host.SetMeters(Arg(a, "actif", false)); return true;
            case "audio.gain": AudioEngine.Current?.SetGain(Arg(a, "source", ""), Arg(a, "db", 0.0)); return true;
            case "audio.muet": AudioEngine.Current?.SetMuted(Arg(a, "source", ""), Arg(a, "muet", false)); return true;
            case "audio.peripheriques": return AudioDevicesDto();
            case "applications": return RunningApps();
            case "fenetres": return Windows();
            case "ecrans": return DisplaysDto();

            // ── Raccourcis ──
            case "raccourci.capturer":
            {
                _captureCts?.Cancel();
                _captureCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                _host.Hotkeys.Apply(Array.Empty<HotkeyBinding>(), Array.Empty<string>()); // désactive les raccourcis pendant la saisie
                try { return await _host.Hotkeys.CaptureNextAsync(_captureCts.Token); }
                catch (OperationCanceledException) { return null; }
                finally { _host.SetConfig(_host.Config); }
            }
            case "raccourci.annuler": _captureCts?.Cancel(); return true;
            case "raccourci.conflit": return HotkeyManager.KnownConflict(Arg(a, "touches", ""));

            // ── Jeux ──
            case "jeux.connus": return GameDetector.KnownGameList.Select(kv => new { exe = kv.Key, name = kv.Value }).OrderBy(x => x.name).ToList();
            case "jeux.sources": return _host.Engine.Games.Summary();
            case "jeux.rescanner": await Task.Run(() => { _host.Engine.Games.Libraries.Rescan(); _host.Engine.Games.ClearCache(); }); return _host.Engine.Games.Summary();
            case "jeux.discord":
            {
                if (AppHost.TestMode) throw new UserFacingException("Indisponible en mode test.");
                if (!await _host.Engine.Games.Discord.RefreshAsync())
                    throw new UserFacingException($"Mise à jour impossible : {_host.Engine.Games.Discord.LastError} La copie locale est gardée.");
                return _host.Engine.Games.Summary();
            }
            case "jeux.actuel": { var g = _host.Engine.CurrentGame ?? _host.Engine.Games.Foreground(); return g == null ? null : new { g.Name, exe = g.ExeName, g.IsKnownGame, g.IsFullscreen }; }

            // ── Bibliothèque ──
            case "biblio.liste":
            {
                var q = Arg(a, "requete", new LibraryQuery());
                return Lib.Query(q).Select(m => Dto.Media(m, Root)).ToList();
            }
            case "biblio.element": { var m = Lib.Get(Arg(a, "id", 0L)); return m == null ? null : Dto.Media(m, Root); }
            case "biblio.usage": return Usage();
            case "biblio.tags": return Lib.AllTags();
            case "biblio.favori": Lib.SetFavorite(Arg(a, "id", 0L), Arg(a, "valeur", false)); return true;
            case "biblio.titre": Lib.SetTitle(Arg(a, "id", 0L), Arg(a, "valeur", "")); return true;
            case "biblio.note": Lib.SetNote(Arg(a, "id", 0L), Arg(a, "valeur", "")); return true;
            case "biblio.etiquettes": Lib.SetTags(Arg(a, "id", 0L), Arg(a, "valeur", new List<string>())); return true;
            case "biblio.marqueurs": Lib.SetMarkers(Arg(a, "id", 0L), Arg(a, "valeur", new List<double>())); return true;
            case "biblio.renommer": return Lib.Rename(Arg(a, "id", 0L), Arg(a, "nom", ""));
            case "biblio.corbeille": foreach (var i in Arg(a, "ids", new List<long>())) Lib.Trash(i); return true;
            case "biblio.restaurer": foreach (var i in Arg(a, "ids", new List<long>())) Lib.Restore(i); return true;
            case "biblio.supprimer": foreach (var i in Arg(a, "ids", new List<long>())) Lib.DeleteForever(i); return true;
            case "biblio.vider": return Lib.EmptyTrash();
            case "biblio.nettoyer": return Lib.AutoCleanup();
            case "biblio.analyser": Lib.Rescan(); return true;
            case "biblio.explorer":
            {
                var m = Lib.Get(Arg(a, "id", 0L));
                if (m == null) { Process.Start("explorer.exe", $"\"{Root}\""); return true; }
                var file = m.Trashed != null ? m.TrashPath ?? m.Path : m.Path;
                Process.Start("explorer.exe", $"/select,\"{file}\"");
                return true;
            }
            case "biblio.dossier": Process.Start("explorer.exe", $"\"{Root}\""); return true;
            case "biblio.copier":
            {
                var files = Arg(a, "ids", new List<long>()).Select(Lib.Get).Where(m => m != null).Select(m => m!.Path).Where(File.Exists).ToArray();
                if (files.Length == 0) throw new UserFacingException("Fichier introuvable.");
                await Ui(() => { var sc = new StringCollection(); sc.AddRange(files); Clipboard.SetFileDropList(sc); return true; });
                return files.Length;
            }
            case "biblio.sources-import": return LibraryStore.DetectImportSources().Select(s => new { name = s.Name, path = s.Path }).ToList();
            case "biblio.importer":
            {
                string? folder = Arg<string?>(a, "dossier", null) ?? await Ui(() => Dialogs.PickFolder(_form, "Choisir le dossier à importer"));
                if (folder == null) return null;
                bool copy = Arg(a, "copier", false);
                var progress = new Progress<(int Done, int Total)>(p => _form.Post(new { evt = "import", data = new { p.Done, p.Total } }));
                return await Task.Run(() => Lib.Import(folder, copy, progress));
            }
            case "biblio.apercu": return await EnsureProxy(Arg(a, "id", 0L));
            case "biblio.ouvrir":
            {
                var m = Lib.Get(Arg(a, "id", 0L)) ?? throw new UserFacingException("Fichier introuvable.");
                Process.Start(new ProcessStartInfo(m.Path) { UseShellExecute = true });
                return true;
            }

            // ── Montage ──
            case "projet.charger": return LoadProject(Arg(a, "id", 0L));
            case "projet.enregistrer":
            {
                var p = a["projet"].Deserialize<EditProject>(JsonOptions) ?? throw new UserFacingException("Projet invalide.");
                p.Modified = DateTime.Now;
                Directory.CreateDirectory(AppPaths.ProjectsDir);
                var path = Path.Combine(AppPaths.ProjectsDir, $"{p.MediaId}.json");
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(p, JsonOptions));
                File.Move(tmp, path, true);
                return true;
            }
            case "projet.reinitialiser":
            {
                var path = Path.Combine(AppPaths.ProjectsDir, $"{Arg(a, "id", 0L)}.json");
                if (File.Exists(path)) File.Delete(path);
                return LoadProject(Arg(a, "id", 0L));
            }
            case "projet.musique": return await Ui(() => Dialogs.OpenFile(_form, "Choisir une musique", "Audio (*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.opus)|*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.opus"));
            case "projet.pistes-audio": return await AudioTracksForPreview(Arg(a, "id", 0L));
            case "projet.forme-onde": return await Waveform(Arg(a, "id", 0L), Arg(a, "piste", 0), Arg(a, "points", 1200));
            case "projet.vignettes": return await Filmstrip(Arg(a, "id", 0L), Arg(a, "nombre", 24));

            // ── Export ──
            case "export.prereglages": return BuiltInPresets.All.Concat(_host.Config.CustomExportPresets).ToList();
            case "export.lancer": return Enqueue(a);
            case "export.estimer": return Estimate(a);
            case "export.liste": return _host.Exports.Jobs.Select(Dto.Job).ToList();
            case "export.annuler": _host.Exports.Cancel(Arg(a, "id", "")); return true;
            case "export.nettoyer": _host.Exports.ClearFinished(); return true;
            case "fichier.glisser":
            {
                // Glisser-déposer d'un vrai fichier (vers Discord, l'Explorateur, un navigateur…) : lancé par la fenêtre Windows
                var files = DraggableFiles(a);
                await Ui(() => { _form.DoDragDrop(new DataObject(DataFormats.FileDrop, files), DragDropEffects.Copy); return true; });
                return true;
            }
            case "fichier.copier":
            {
                var files = DraggableFiles(a);
                await Ui(() => { var sc = new StringCollection(); sc.AddRange(files); Clipboard.SetFileDropList(sc); return true; });
                return files.Length;
            }
            case "export.ouvrir":
            {
                var f = Arg(a, "fichier", "");
                if (File.Exists(f)) Process.Start("explorer.exe", $"/select,\"{f}\"");
                return true;
            }
            case "partage.ouvrir":
            {
                // Page d'envoi de la plateforme, ouverte à la demande de l'utilisateur (aucune adresse libre : liste fixe)
                var url = Arg(a, "plateforme", "") switch
                {
                    "discord" => "discord://-/channels/@me",
                    "youtube" => "https://www.youtube.com/upload",
                    "tiktok" => "https://www.tiktok.com/tiktokstudio/upload",
                    "reddit" => "https://www.reddit.com/submit",
                    "facebook" => "https://www.facebook.com/",
                    "x" => "https://x.com/compose/post",
                    _ => throw new UserFacingException("Plateforme inconnue."),
                };
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                catch when (url.StartsWith("discord:"))
                {
                    // Application Discord absente : version web
                    Process.Start(new ProcessStartInfo("https://discord.com/channels/@me") { UseShellExecute = true });
                }
                return true;
            }
            case "partage.discord":
            {
                var m = Lib.Get(Arg(a, "id", 0L)) ?? throw new UserFacingException("Fichier introuvable.");
                await DiscordWebhook.SendAsync(_host.Config.Share.DiscordWebhookUrl, m.Path, Arg(a, "message", ""));
                return true;
            }

            // ── Divers ──
            case "dialogue.dossier": return await Ui(() => Dialogs.PickFolder(_form, Arg(a, "titre", "Choisir un dossier")));
            case "journaux.exporter": return await ExportLogs();
            case "journaux.ouvrir": Process.Start("explorer.exe", $"\"{AppPaths.LogDir}\""); return true;
            case "licences": return Licenses();
            case "fenetre.reduire": case "fenetre.agrandir": case "fenetre.fermer":
                _form.BeginInvoke(() => _form.WindowCommand(cmd[8..]));
                return true;
            case "fenetre.etat": return await Ui(() => _form.WindowState == FormWindowState.Maximized);
            case "app.quitter": _form.BeginInvoke(() => Program.Quit()); return true;
            case "app.zoom": _form.BeginInvoke(() => _form.SetZoom(Arg(a, "facteur", 1.0))); return true;
            case "api.jeton": return LocalApiToken();
            default: throw new UserFacingException($"Commande inconnue : {cmd}");
        }
    }

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".webm", ".avi", ".gif", ".webp", ".png", ".jpg", ".jpeg", ".mp3", ".wav", ".flac", ".m4a", ".ogg", ".opus",
    };

    /// <summary>Fichiers à glisser ou copier : clips de la bibliothèque (ids) ou fichiers exportés (chemins), existants et multimédias.</summary>
    private string[] DraggableFiles(JsonObject a)
    {
        var files = Arg(a, "ids", new List<long>()).Select(Lib.Get).Where(m => m != null).Select(m => m!.Path)
            .Concat(Arg(a, "fichiers", new List<string>()))
            .Where(f => File.Exists(f) && MediaExtensions.Contains(Path.GetExtension(f)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) throw new UserFacingException("Fichier introuvable : il a peut-être été déplacé ou supprimé.");
        return files;
    }

    private Task<T> Ui<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>();
        _form.BeginInvoke(() => { try { tcs.SetResult(f()); } catch (Exception ex) { tcs.SetException(ex); } });
        return tcs.Task;
    }

    // ───────────────────────────── État ─────────────────────────────

    private object State() => new
    {
        version = Application.ProductVersion.Split('+')[0],
        portable = AppPaths.IsPortable,
        config = _host.Config,
        stats = Dto.Stats(_host.Engine.GetStats()),
        conflicts = _host.HotkeyConflicts,
        encoders = _host.Encoders.Select(Dto.Encoder).ToList(),
        gpu = _host.GpuName,
        displays = DisplaysDto(),
        adapters = Displays.GetAdapters().Where(x => !x.IsSoftware).GroupBy(x => x.Name).Select(g => new { g.First().Index, g.First().Name, g.First().Vendor, memory = g.First().DedicatedMemoryMb }).ToList(),
        audio = AudioDevicesDto(),
        presets = BuiltInPresets.All.Concat(_host.Config.CustomExportPresets).ToList(),
        jobs = _host.Exports.Jobs.Select(Dto.Job).ToList(),
        paths = new { config = AppPaths.ConfigFile, logs = AppPaths.LogDir, data = AppPaths.LocalDir, clips = Root, defaultClips = AppPaths.DefaultClipsDir },
        startup = StartupRegistration.IsSet(),
        rnnoise = MicFilter.FindRnnoiseModel() != null,
        memoryGb = Math.Round(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0, 1),
        bufferEstimate = RecorderEngineEstimate(),
    };

    private object RecorderEngineEstimate()
    {
        var d = Displays.Find(_host.Config.Capture.MonitorDevice) ?? Displays.GetDisplays().FirstOrDefault(x => x.IsPrimary);
        long bytes = ZunClip.Core.Recording.RecorderEngine.EstimateBufferBytes(_host.Config, d?.Width ?? 1920, d?.Height ?? 1080);
        return new { bytes, perMinute = bytes / Math.Max(1, _host.Config.Buffer.DurationSeconds) * 60 };
    }

    private static object DisplaysDto() => Displays.GetDisplays().Select(d => new
    {
        id = d.DeviceName, name = d.FriendlyName, d.Label, d.Width, d.Height, hz = d.RefreshHz, hdr = d.IsHdr, primary = d.IsPrimary, adapter = d.AdapterName,
    }).ToList();

    private static object AudioDevicesDto() => new
    {
        outputs = AudioDevices.List(false),
        inputs = AudioDevices.List(true),
        perApp = AudioDevices.ProcessLoopbackSupported,
    };

    /// <summary>Applications ayant une fenêtre visible (pour choisir une source audio ou une fenêtre à capturer).</summary>
    private static object RunningApps()
    {
        var seen = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h) || Native.IsCloaked(h)) return true;
            var title = Native.GetWindowTitle(h);
            if (string.IsNullOrWhiteSpace(title)) return true;
            Native.GetWindowThreadProcessId(h, out uint pid);
            var path = Native.GetProcessPath(pid);
            if (path == null) return true;
            var exe = Path.GetFileName(path);
            if (exe.Equals("ZunClip.exe", StringComparison.OrdinalIgnoreCase) || exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) return true;
            if (!seen.ContainsKey(exe))
            {
                string name = exe;
                try { var v = FileVersionInfo.GetVersionInfo(path); if (!string.IsNullOrWhiteSpace(v.FileDescription)) name = v.FileDescription!; } catch { }
                seen[exe] = new { exe, name, title };
            }
            return true;
        }, IntPtr.Zero);
        return seen.Values.ToList();
    }

    private static object Windows()
    {
        var list = new List<object>();
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h) || Native.IsCloaked(h)) return true;
            var title = Native.GetWindowTitle(h);
            if (string.IsNullOrWhiteSpace(title)) return true;
            Native.GetWindowThreadProcessId(h, out uint pid);
            var path = Native.GetProcessPath(pid);
            if (path == null) return true;
            var exe = Path.GetFileName(path);
            if (exe.Equals("ZunClip.exe", StringComparison.OrdinalIgnoreCase)) return true;
            list.Add(new { exe, title });
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private object Usage()
    {
        var u = Lib.Usage();
        return new
        {
            total = u.TotalBytes, trash = u.TrashBytes, count = u.Count, trashCount = u.TrashCount, free = u.DiskFreeBytes, disk = u.DiskTotalBytes,
            games = u.Games.Select(g => new { g.Game, exe = g.GameExe, g.Count, bytes = g.Bytes, icon = Dto.FileUrl(g.Icon, Root) }).ToList(),
        };
    }

    // ───────────────────────────── Aperçu (proxy) pour les formats non lisibles ─────────────────────────────

    private async Task<object?> EnsureProxy(long id)
    {
        var m = Lib.Get(id) ?? throw new UserFacingException("Fichier introuvable.");
        if (m.Playable) return Dto.Media(m, Root);
        if (m.Proxy != null && File.Exists(m.Proxy)) return Dto.Media(m, Root);
        Directory.CreateDirectory(AppPaths.ProxyDir);
        var proxy = Path.Combine(AppPaths.ProxyDir, $"{id}.mp4");
        // H.264 dans MKV : simple changement de conteneur (instantané). Sinon : réencodage rapide en H.264.
        bool copy = m.VideoCodec == "h264";
        var args = new List<string> { "-i", m.Path, "-map", "0:v:0", "-map", "0:a?" };
        if (copy) args.AddRange(new[] { "-c:v", "copy" });
        else args.AddRange(new[] { "-c:v", _host.EncoderFor("h264", true), "-b:v", "12M", "-pix_fmt", "yuv420p" });
        args.AddRange(new[] { "-c:a", "aac", "-b:a", "160k", "-movflags", "+faststart", proxy });
        _form.Post(new { evt = "apercu", data = new { id, progress = 0.0 } });
        var r = await FfmpegProcess.RunAsync(args, m.Duration, p => _form.Post(new { evt = "apercu", data = new { id, progress = p } }));
        if (!r.Ok) throw new UserFacingException("Impossible de préparer l'aperçu de ce fichier.", r.ErrorSummary);
        Lib.SetProxy(id, proxy);
        return Dto.Media(Lib.Get(id)!, Root);
    }

    // ───────────────────────────── Montage ─────────────────────────────

    private object LoadProject(long id)
    {
        var m = Lib.Get(id) ?? throw new UserFacingException("Ce clip n'existe plus.");
        var path = Path.Combine(AppPaths.ProjectsDir, $"{id}.json");
        if (File.Exists(path))
        {
            try
            {
                var p = JsonSerializer.Deserialize<EditProject>(File.ReadAllText(path), JsonOptions);
                if (p != null && p.Segments.Count > 0) { FixSources(p); return new { project = p, media = Dto.Media(m, Root), saved = true }; }
            }
            catch (Exception ex) { Log.Warn($"Projet {id} illisible, nouveau projet", ex); }
        }
        return new { project = NewProject(m, _host.Config), media = Dto.Media(m, Root), saved = false };
    }

    /// <summary>Les fichiers renommés ou déplacés gardent leur projet : on remet le chemin actuel.</summary>
    private void FixSources(EditProject p)
    {
        foreach (var s in p.Segments)
        {
            var item = Lib.Get(s.MediaId);
            if (item != null) s.Source = item.Path;
        }
    }

    public static EditProject NewProject(MediaItem m, AppConfig? cfg = null)
    {
        var p = new EditProject { MediaId = m.Id, Name = Path.GetFileNameWithoutExtension(m.Path) };
        p.Segments.Add(new Segment { Source = m.Path, MediaId = m.Id, In = 0, Out = m.Duration });
        // Fichier multipiste « Mix + sources » : par défaut on mixe les sources séparées (réglables), Mix désactivé.
        bool hasMix = m.AudioTracks.Count > 1 && m.AudioTracks[0].Equals("Mix", StringComparison.OrdinalIgnoreCase);
        for (int i = 0; i < m.AudioTracks.Count; i++)
        {
            // Une source réglée « hors du Mix » (Aux = tout le PC) contient déjà le jeu et le chat : désactivée au départ.
            bool outOfMix = hasMix && cfg?.Audio.Sources.Any(s => !s.InMix && s.Name.Equals(m.AudioTracks[i], StringComparison.OrdinalIgnoreCase)) == true;
            p.Tracks.Add(new TrackMix { Index = i, Name = m.AudioTracks[i], Enabled = (!hasMix || i > 0) && !outOfMix });
        }
        return p;
    }

    /// <summary>
    /// Chaque piste audio du clip dans son propre fichier (copie sans réencodage, gardée en cache), pour que l'aperçu
    /// du montage joue les pistes séparément avec leur volume et leur bouton muet, comme l'export.
    /// </summary>
    private async Task<object> AudioTracksForPreview(long id)
    {
        var m = Lib.Get(id) ?? throw new UserFacingException("Fichier introuvable.");
        var dir = Path.Combine(AppPaths.CacheDir, "pistes");
        Directory.CreateDirectory(dir);
        var list = new List<object>();
        for (int i = 0; i < m.AudioTracks.Count; i++)
        {
            var dst = Path.Combine(dir, $"{id}-{i}.m4a");
            bool fresh = File.Exists(dst) && new FileInfo(dst).Length > 0 && File.GetLastWriteTimeUtc(dst) > File.GetLastWriteTimeUtc(m.Path);
            if (!fresh)
            {
                // AAC : simple copie. Opus ou FLAC : réencodé en AAC (lisible par l'aperçu).
                var r = await FfmpegProcess.RunAsync(new[] { "-i", m.Path, "-map", $"0:a:{i}", "-vn", "-c:a", "copy", "-movflags", "+faststart", dst });
                if (!r.Ok) r = await FfmpegProcess.RunAsync(new[] { "-i", m.Path, "-map", $"0:a:{i}", "-vn", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", dst });
                if (!r.Ok) { Log.Warn($"Aperçu : piste {i} de {m.Path} non extraite"); continue; }
            }
            list.Add(new { index = i, url = Dto.FileUrl(dst, Root) });
        }
        return list;
    }

    private async Task<object> Waveform(long id, int track, int points)
    {
        var m = Lib.Get(id) ?? throw new UserFacingException("Fichier introuvable.");
        points = Math.Clamp(points, 100, 6000);
        var cache = Path.Combine(AppPaths.CacheDir, "ondes", $"{id}-{track}-{points}.json");
        if (File.Exists(cache) && File.GetLastWriteTimeUtc(cache) > File.GetLastWriteTimeUtc(m.Path)) return JsonSerializer.Deserialize<float[]>(await File.ReadAllTextAsync(cache))!;
        // Audio décodé en 8 kHz mono flottant puis réduit à N pics : rapide même pour un long enregistrement.
        const int rate = 8000;
        var tmp = Path.Combine(AppPaths.CacheDir, $"onde-{id}-{track}.raw");
        var r = await FfmpegProcess.RunAsync(new[] { "-i", m.Path, "-map", $"0:a:{track}", "-ac", "1", "-ar", rate.ToString(), "-f", "f32le", tmp });
        if (!r.Ok) return Array.Empty<float>();
        var bytes = await File.ReadAllBytesAsync(tmp);
        File.Delete(tmp);
        int n = bytes.Length / 4;
        var peaks = new float[points];
        double per = n / (double)points;
        for (int p = 0; p < points; p++)
        {
            int a = (int)(p * per), b = Math.Min(n, (int)((p + 1) * per));
            float max = 0;
            for (int i = a; i < b; i++) { float v = Math.Abs(BitConverter.ToSingle(bytes, i * 4)); if (v > max) max = v; }
            peaks[p] = MathF.Round(Math.Min(1, max), 3);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        await File.WriteAllTextAsync(cache, JsonSerializer.Serialize(peaks));
        return peaks;
    }

    /// <summary>Bande d'images pour la ligne de temps (une seule image JPG composée).</summary>
    private async Task<object?> Filmstrip(long id, int count)
    {
        var m = Lib.Get(id) ?? throw new UserFacingException("Fichier introuvable.");
        count = Math.Clamp(count, 4, 60);
        var file = Path.Combine(AppPaths.CacheDir, "bandes", $"{id}-{count}.jpg");
        if (!File.Exists(file) || File.GetLastWriteTimeUtc(file) < File.GetLastWriteTimeUtc(m.Path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            double fps = count / Math.Max(0.5, m.Duration);
            var r = await FfmpegProcess.RunAsync(new[] { "-skip_frame", "nokey", "-i", m.Path, "-vf", $"fps={FfmpegProcess.Inv(fps)},scale=-2:90,tile={count}x1", "-frames:v", "1", "-q:v", "5", file });
            if (!r.Ok)
                r = await FfmpegProcess.RunAsync(new[] { "-i", m.Path, "-vf", $"fps={FfmpegProcess.Inv(fps)},scale=-2:90,tile={count}x1", "-frames:v", "1", "-q:v", "5", file });
            if (!r.Ok) return null;
        }
        return new { url = Dto.FileUrl(file, Root), count };
    }

    // ───────────────────────────── Export ─────────────────────────────

    private (ExportRequest Req, string Title) BuildRequest(JsonObject a)
    {
        var preset = a["prereglage"].Deserialize<ExportPreset>(JsonOptions) ?? throw new UserFacingException("Choisissez un format d'export.");
        EditProject project;
        if (a["projet"] is JsonObject po) project = po.Deserialize<EditProject>(JsonOptions)!;
        else
        {
            var item = Lib.Get(Arg(a, "id", 0L)) ?? throw new UserFacingException("Ce clip n'existe plus.");
            project = NewProject(item, _host.Config);
            double tin = Arg(a, "debut", 0.0), tout = Arg(a, "fin", 0.0);
            if (tout > tin) { project.Segments[0].In = tin; project.Segments[0].Out = tout; }
        }
        if (project.Segments.Count == 0) throw new UserFacingException("Le montage est vide.");
        var first = Lib.Get(project.Segments[0].MediaId);
        FixSources(project);
        foreach (var s in project.Segments)
            if (!File.Exists(s.Source)) throw new UserFacingException($"Le fichier source « {Path.GetFileName(s.Source)} » est introuvable.");
        var name = string.IsNullOrWhiteSpace(project.Name) ? Path.GetFileNameWithoutExtension(project.Segments[0].Source) : project.Name;
        var dir = Path.Combine(Root, "Exports");
        var ext = preset.Container;
        var output = Path.Combine(dir, $"{ClipNaming.Sanitize(name)} - {ClipNaming.Sanitize(preset.Name)}.{ext}");
        for (int i = 2; File.Exists(output); i++) output = Path.Combine(dir, $"{ClipNaming.Sanitize(name)} - {ClipNaming.Sanitize(preset.Name)} ({i}).{ext}");
        var trackCounts = project.Segments.Select(s => s.MediaId).Distinct().ToDictionary(i => i, i => Lib.Get(i)?.AudioTracks.Count ?? 0);
        string? ass = project.Captions.Count > 0 ? Captions.BuildAss(project, preset, first?.Width ?? 1920, first?.Height ?? 1080) : null;
        var req = new ExportRequest
        {
            Project = project, Preset = preset, OutputPath = output,
            SourceWidth = first?.Width > 0 ? first.Width : 1920, SourceHeight = first?.Height > 0 ? first.Height : 1080, SourceFps = first?.Fps > 0 ? first.Fps : 60,
            TrackCountOf = src => project.Segments.Where(s => s.Source == src).Select(s => trackCounts.GetValueOrDefault(s.MediaId)).FirstOrDefault(),
            EncoderFor = _host.EncoderFor,
            AssContent = ass,
        };
        return (req, name);
    }

    private object Enqueue(JsonObject a)
    {
        var (req, title) = BuildRequest(a);
        var job = _host.Exports.Enqueue(title, req);
        return Dto.Job(job);
    }

    private object Estimate(JsonObject a)
    {
        var (req, _) = BuildRequest(a);
        var plan = ExportPlanner.Build(req);
        return new { bytes = (long)plan.EstimatedBytes, plan.Width, plan.Height, plan.Fps, plan.Duration, plan.Warning, encoder = req.EncoderFor?.Invoke(req.Preset.Codec, req.Preset.UseHardware) };
    }

    // ───────────────────────────── Journaux, licences ─────────────────────────────

    private async Task<string?> ExportLogs()
    {
        var path = await Ui(() => Dialogs.SaveFile(_form, "Exporter les journaux", $"zunclip-journaux-{DateTime.Now:yyyy-MM-dd_HH-mm}.zip", "Archive ZIP (*.zip)|*.zip"));
        if (path == null) return null;
        Log.Flush();
        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var f in Directory.GetFiles(AppPaths.LogDir))
        {
            using var src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var entry = zip.CreateEntry(Path.GetFileName(f));
            using var dst = entry.Open();
            await src.CopyToAsync(dst);
        }
        // Réglages SANS les secrets (jeton de l'API, adresse du webhook)
        var cfg = ConfigStore.Clone(_host.Config);
        cfg.Api.Token = "(masqué)";
        cfg.Share.DiscordWebhookUrl = string.IsNullOrEmpty(cfg.Share.DiscordWebhookUrl) ? "" : "(masqué)";
        var ce = zip.CreateEntry("reglages.json");
        using (var w = new StreamWriter(ce.Open())) await w.WriteAsync(JsonSerializer.Serialize(cfg, ConfigStore.Json));
        var se = zip.CreateEntry("systeme.txt");
        using (var w = new StreamWriter(se.Open()))
        {
            await w.WriteLineAsync($"ZunClip {Application.ProductVersion}");
            await w.WriteLineAsync($"Windows {Environment.OSVersion.Version}, {Environment.ProcessorCount} threads, {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0:0.0} Go");
            foreach (var ad in Displays.GetAdapters()) await w.WriteLineAsync($"GPU : {ad.Name} ({ad.DedicatedMemoryMb} Mo)");
            foreach (var d in Displays.GetDisplays()) await w.WriteLineAsync($"Écran : {d.Label} HDR={d.IsHdr}");
            await w.WriteLineAsync($"Encodeurs : {string.Join(", ", _host.Encoders.Select(e => e.Name))}");
        }
        return path;
    }

    private static object Licenses()
    {
        var file = Path.Combine(AppPaths.AppDir, "LICENCES.txt");
        return File.Exists(file) ? File.ReadAllText(file) : "Fichier des licences introuvable.";
    }

    private object LocalApiToken() => new { _host.Config.Api.Token, _host.Config.Api.Port, url = $"http://127.0.0.1:{_host.Config.Api.Port}/api/clip?jeton={_host.Config.Api.Token}" };
}

/// <summary>Boîtes de dialogue Windows natives (thread de l'interface uniquement).</summary>
public static class Dialogs
{
    public static string? PickFolder(IWin32Window owner, string title)
    {
        using var d = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, ShowNewFolderButton = true };
        return d.ShowDialog(owner) == DialogResult.OK ? d.SelectedPath : null;
    }

    public static string? OpenFile(IWin32Window owner, string title, string filter)
    {
        using var d = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return d.ShowDialog(owner) == DialogResult.OK ? d.FileName : null;
    }

    public static string? SaveFile(IWin32Window owner, string title, string name, string filter)
    {
        using var d = new SaveFileDialog { Title = title, FileName = name, Filter = filter, OverwritePrompt = true };
        return d.ShowDialog(owner) == DialogResult.OK ? d.FileName : null;
    }
}
