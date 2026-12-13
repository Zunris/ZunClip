using System.Reflection;
using ZunClip.Core.Infrastructure;
using Velopack;
using Velopack.Sources;

namespace ZunClip.App;

/// <summary>
/// Mises à jour automatiques (Velopack), à partir des versions publiées sur GitHub.
/// N'a lieu que si l'option est activée : on demande à GitHub la dernière version, sans envoyer aucune donnée personnelle.
/// La mise à jour est téléchargée en arrière-plan, puis installée à la fermeture ou au prochain démarrage
/// (jamais pendant un enregistrement).
/// </summary>
public sealed class Updater
{
    /// <summary>Dépôt GitHub des versions (défini à la compilation : -p:RepositoryUrl=…).</summary>
    public static string RepoUrl { get; } = typeof(Updater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "RepositoryUrl")?.Value ?? "";

    private readonly UpdateManager? _mgr;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private VelopackAsset? _ready;

    /// <summary>indisponible, attente, verification, telechargement, pret, ajour, erreur.</summary>
    public string Status { get; private set; } = "attente";
    public int Progress { get; private set; }
    public string? NewVersion { get; private set; }
    public string? Error { get; private set; }
    public DateTime? LastCheck { get; private set; }
    public event Action? Changed;

    public Updater()
    {
        if (string.IsNullOrEmpty(RepoUrl)) { Status = "indisponible"; return; }
        try
        {
            var mgr = new UpdateManager(new GithubSource(RepoUrl, null, false));
            if (!mgr.IsInstalled) { Status = "indisponible"; return; }
            _mgr = mgr;
            _ready = mgr.UpdatePendingRestart;
            if (_ready != null) { Status = "pret"; NewVersion = _ready.Version.ToString(); }
        }
        catch (Exception ex) { Log.Warn("Mises à jour indisponibles", ex); Status = "indisponible"; }
    }

    /// <summary>Installé par l'installateur (les copies portables ou de développement ne se mettent pas à jour).</summary>
    public bool Available => _mgr != null;
    public bool Pending => _ready != null;

    public string CurrentVersion
    {
        get
        {
            var v = _mgr?.CurrentVersion?.ToString() ?? Application.ProductVersion;
            int plus = v.IndexOf('+');
            return plus > 0 ? v[..plus] : v;
        }
    }

    /// <summary>Cherche une nouvelle version et la télécharge. Renvoie vrai si une mise à jour est prête.</summary>
    public async Task<bool> CheckAsync()
    {
        if (_mgr == null) return false;
        if (!await _gate.WaitAsync(0)) return Pending;
        try
        {
            Error = null;
            Set("verification");
            var info = await _mgr.CheckForUpdatesAsync();
            LastCheck = DateTime.Now;
            if (info == null) { Set(_ready != null ? "pret" : "ajour"); return _ready != null; }
            NewVersion = info.TargetFullRelease.Version.ToString();
            Progress = 0;
            Set("telechargement");
            await _mgr.DownloadUpdatesAsync(info, p => { Progress = p; Changed?.Invoke(); });
            _ready = info.TargetFullRelease;
            Log.Info($"Mise à jour {NewVersion} téléchargée : installée à la fermeture de ZunClip");
            Set("pret");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Recherche de mise à jour", ex);
            Error = ex is HttpRequestException ? "Pas de connexion à GitHub." : ex.Message;
            Set("erreur");
            return false;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// À appeler juste avant de quitter : lance l'installateur, qui attend la fermeture de ZunClip,
    /// installe la mise à jour sans fenêtre et relance ZunClip si demandé.
    /// </summary>
    public void ApplyOnExit(bool restart)
    {
        if (_mgr == null || _ready == null) return;
        try
        {
            Log.Info($"Installation de la mise à jour {_ready.Version}{(restart ? " puis redémarrage" : "")}");
            _mgr.WaitExitThenApplyUpdates(_ready, silent: true, restart: restart);
        }
        catch (Exception ex) { Log.Warn("Installation de la mise à jour", ex); }
    }

    private void Set(string status) { Status = status; Changed?.Invoke(); }

    public object Dto() => new
    {
        disponible = Available, statut = Status, progression = Progress, version = CurrentVersion, nouvelle = NewVersion,
        erreur = Error, derniereVerif = LastCheck, depot = RepoUrl,
    };
}
