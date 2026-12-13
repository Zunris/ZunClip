using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;

namespace ZunClip.Core.Export;

public enum ExportStatus { EnAttente, EnCours, Termine, Echec, Annule }

/// <summary>Un export dans la file d'attente.</summary>
public sealed class ExportJob
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..10];
    public required string Title { get; init; }
    public required ExportRequest Request { get; init; }
    public ExportStatus Status { get; internal set; } = ExportStatus.EnAttente;
    public double Progress { get; internal set; }
    public string? Error { get; internal set; }
    public string? Warning { get; internal set; }
    public List<string> Outputs { get; internal set; } = new();
    public long OutputBytes { get; internal set; }
    public double EstimatedBytes { get; internal set; }
    public DateTime Created { get; } = DateTime.Now;
    public DateTime? Started { get; internal set; }
    public DateTime? Finished { get; internal set; }
    internal CancellationTokenSource Cts { get; } = new();

    /// <summary>Temps restant estimé (d'après l'avancement).</summary>
    public TimeSpan? Remaining => Status == ExportStatus.EnCours && Started != null && Progress > 0.02
        ? TimeSpan.FromSeconds((DateTime.Now - Started.Value).TotalSeconds * (1 - Progress) / Progress) : null;
}

/// <summary>
/// File d'export en arrière-plan : un export à la fois, ffmpeg en priorité basse (le jeu reste fluide).
/// Une taille cible dépassée (Discord) relance automatiquement l'encodage avec un débit réduit.
/// </summary>
public sealed class ExportQueue : IDisposable
{
    private readonly List<ExportJob> _jobs = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _runner;

    /// <summary>Changement d'état ou de progression d'un export.</summary>
    public event Action<ExportJob>? Changed;
    /// <summary>Export terminé avec succès (pour l'ajouter à la bibliothèque).</summary>
    public event Action<ExportJob>? Completed;

    /// <summary>Police TTF utilisée pour les textes et sous-titres.</summary>
    public static string? FontPath { get; set; }

    public ExportQueue() { _runner = Task.Run(RunLoop); }

    public IReadOnlyList<ExportJob> Jobs { get { lock (_jobs) return _jobs.ToList(); } }

    public ExportJob Enqueue(string title, ExportRequest req)
    {
        var job = new ExportJob { Title = title, Request = req };
        try { job.EstimatedBytes = ExportPlanner.Build(req).EstimatedBytes; } catch { }
        lock (_jobs) _jobs.Add(job);
        Changed?.Invoke(job);
        _signal.Release();
        return job;
    }

    public void Cancel(string id)
    {
        ExportJob? j;
        lock (_jobs) j = _jobs.FirstOrDefault(x => x.Id == id);
        if (j == null) return;
        if (j.Status == ExportStatus.EnAttente) { j.Status = ExportStatus.Annule; Changed?.Invoke(j); }
        j.Cts.Cancel();
    }

    /// <summary>Retire les exports terminés, échoués ou annulés de la liste.</summary>
    public void ClearFinished()
    {
        lock (_jobs) _jobs.RemoveAll(j => j.Status is ExportStatus.Termine or ExportStatus.Echec or ExportStatus.Annule);
    }

    private async Task RunLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try { await _signal.WaitAsync(_cts.Token); } catch (OperationCanceledException) { return; }
            ExportJob? job;
            lock (_jobs) job = _jobs.FirstOrDefault(j => j.Status == ExportStatus.EnAttente);
            if (job == null) continue;
            await RunJob(job);
        }
    }

    private async Task RunJob(ExportJob job)
    {
        job.Status = ExportStatus.EnCours;
        job.Started = DateTime.Now;
        Changed?.Invoke(job);
        var work = Path.Combine(AppPaths.CacheDir, "export", job.Id);
        try
        {
            Directory.CreateDirectory(work);
            Directory.CreateDirectory(Path.GetDirectoryName(job.Request.OutputPath)!);
            if (FontPath != null && File.Exists(FontPath)) File.Copy(FontPath, Path.Combine(work, "police.ttf"), true);
            var req = job.Request;
            double factor = 1.0;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var r = new ExportRequest
                {
                    Project = req.Project, Preset = req.Preset, OutputPath = req.OutputPath, SourceWidth = req.SourceWidth, SourceHeight = req.SourceHeight,
                    SourceFps = req.SourceFps, TrackCountOf = req.TrackCountOf, EncoderFor = req.EncoderFor, WorkDir = work, FontFile = "police.ttf",
                    AssFile = req.AssFile, AssContent = req.AssContent, BitrateFactor = factor,
                };
                if (req.AssContent is { } ass) { File.WriteAllText(Path.Combine(work, "sous-titres.ass"), ass); r = With(r, "sous-titres.ass"); }
                var plan = ExportPlanner.Build(r);
                job.Warning = plan.Warning;
                foreach (var (name, content) in plan.TextFiles) File.WriteAllText(Path.Combine(work, name), content);
                var tmpOutputs = plan.Outputs;
                var res = await FfmpegProcess.RunAsync(plan.Args, plan.Duration, p => { job.Progress = p; Changed?.Invoke(job); },
                    job.Cts.Token, lowPriority: true, workDir: work);
                if (!res.Ok)
                {
                    // Encodeur matériel indisponible (pilote, autre logiciel) : nouvel essai avec l'encodeur processeur.
                    if (req.Preset.UseHardware && plan.Encoder.Contains('_') && attempt == 0)
                    {
                        Log.Warn($"Export « {job.Title} » : l'encodeur {plan.Encoder} a échoué, nouvel essai sans accélération matérielle");
                        req = WithoutHardware(req);
                        continue;
                    }
                    throw new UserFacingException("L'export a échoué.", res.ErrorSummary);
                }
                job.Outputs = plan.Outputs.Where(File.Exists).ToList();
                job.OutputBytes = job.Outputs.Sum(f => new FileInfo(f).Length);
                // Taille cible dépassée : on recommence avec un débit plus bas.
                if (req.Preset.TargetSizeMb > 0 && job.OutputBytes > req.Preset.TargetSizeMb * 1_000_000)
                {
                    factor *= 0.97 * req.Preset.TargetSizeMb * 1_000_000 / job.OutputBytes;
                    Log.Info($"Export « {job.Title} » : {job.OutputBytes / 1e6:0.0} Mo > {req.Preset.TargetSizeMb} Mo, nouvel essai à {factor:P0} du débit");
                    continue;
                }
                break;
            }
            if (req.Preset.TargetSizeMb > 0 && job.OutputBytes > req.Preset.TargetSizeMb * 1_000_000)
                job.Warning = $"Le fichier fait {job.OutputBytes / 1e6:0.0} Mo, au-dessus de {req.Preset.TargetSizeMb:0} Mo. Raccourcissez le clip.";
            job.Status = ExportStatus.Termine;
            job.Progress = 1;
            Log.Info($"Export terminé : {string.Join(", ", job.Outputs)} ({job.OutputBytes / 1e6:0.0} Mo)");
            Completed?.Invoke(job);
        }
        catch (OperationCanceledException)
        {
            job.Status = ExportStatus.Annule;
            foreach (var f in ExpectedOutputs(job)) try { if (File.Exists(f)) File.Delete(f); } catch { }
        }
        catch (UserFacingException ex)
        {
            job.Status = ExportStatus.Echec;
            job.Error = ex.Message + (ex.TechnicalDetail != null ? " (" + ex.TechnicalDetail + ")" : "");
            foreach (var f in ExpectedOutputs(job)) try { if (File.Exists(f)) File.Delete(f); } catch { }
        }
        catch (Exception ex)
        {
            job.Status = ExportStatus.Echec;
            job.Error = ex is IOException { HResult: unchecked((int)0x80070070) } ? "Disque plein : libérez de l'espace puis relancez l'export." : "L'export a échoué : " + ex.Message;
            Log.Error($"Export « {job.Title} »", ex);
        }
        finally
        {
            job.Finished = DateTime.Now;
            try { Directory.Delete(work, true); } catch { }
            Changed?.Invoke(job);
        }
    }

    private static IEnumerable<string> ExpectedOutputs(ExportJob job) => job.Outputs.Count > 0 ? job.Outputs : new[] { job.Request.OutputPath };

    private static ExportRequest With(ExportRequest r, string ass) => new()
    {
        Project = r.Project, Preset = r.Preset, OutputPath = r.OutputPath, SourceWidth = r.SourceWidth, SourceHeight = r.SourceHeight, SourceFps = r.SourceFps,
        TrackCountOf = r.TrackCountOf, EncoderFor = r.EncoderFor, WorkDir = r.WorkDir, FontFile = r.FontFile, AssFile = ass, AssContent = r.AssContent, BitrateFactor = r.BitrateFactor,
    };

    private static ExportRequest WithoutHardware(ExportRequest r)
    {
        var p = System.Text.Json.JsonSerializer.Deserialize<ExportPreset>(System.Text.Json.JsonSerializer.Serialize(r.Preset))!;
        p.UseHardware = false;
        return new ExportRequest
        {
            Project = r.Project, Preset = p, OutputPath = r.OutputPath, SourceWidth = r.SourceWidth, SourceHeight = r.SourceHeight, SourceFps = r.SourceFps,
            TrackCountOf = r.TrackCountOf, EncoderFor = r.EncoderFor, WorkDir = r.WorkDir, FontFile = r.FontFile, AssFile = r.AssFile, AssContent = r.AssContent,
        };
    }

    public void Dispose()
    {
        _cts.Cancel();
        lock (_jobs) foreach (var j in _jobs) j.Cts.Cancel();
        try { _runner.Wait(3000); } catch { }
    }
}
