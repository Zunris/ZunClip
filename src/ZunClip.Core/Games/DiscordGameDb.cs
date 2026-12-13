using System.Net.Http;
using System.Text.Json;
using ZunClip.Core.Infrastructure;

namespace ZunClip.Core.Games;

/// <summary>
/// Base des jeux détectables de Discord (des dizaines de milliers de jeux, avec leurs exécutables).
/// Téléchargée en arrière-plan une fois par semaine (si l'option est activée), gardée en cache sur le disque :
/// si l'adresse ne répond plus ou change de format, la copie locale continue de servir.
/// Seule donnée échangée : une requête de lecture vers discord.com, sans aucune information sur l'utilisateur.
/// </summary>
public sealed class DiscordGameDb
{
    public const string Url = "https://discord.com/api/applications/detectable";
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

    /// <summary>Nom de fichier → candidats (suffixe de chemin en minuscules avec « / », nom du jeu).</summary>
    private volatile Dictionary<string, List<(string Suffix, string Name)>> _index = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Noms d'exécutables trop courants pour identifier un jeu sans le reste du chemin.</summary>
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "game.exe", "launcher.exe", "client.exe", "start.exe", "play.exe", "main.exe", "app.exe", "run.exe", "nw.exe", "java.exe",
        "javaw.exe", "python.exe", "pythonw.exe", "electron.exe", "win64.exe", "x64.exe", "bin.exe", "setup.exe", "update.exe",
        "game-win64-shipping.exe", "client-win64-shipping.exe", "unityplayer.exe", "love.exe", "godot.exe", "server.exe",
    };

    public string CacheFile { get; }

    public DiscordGameDb(string? cacheFile = null)
    {
        CacheFile = cacheFile ?? Path.Combine(AppPaths.LocalDir, "jeux", "discord-detectable.json");
    }
    public int Count { get; private set; }
    public DateTime? Updated { get; private set; }
    public string? LastError { get; private set; }
    public event Action? Changed;

    /// <summary>Charge la copie locale (rapide, sans réseau).</summary>
    public void LoadCache()
    {
        try
        {
            if (!File.Exists(CacheFile)) return;
            using var s = File.OpenRead(CacheFile);
            var idx = Parse(s, out int games);
            if (games > 0) { _index = idx; Count = games; Updated = File.GetLastWriteTime(CacheFile); }
        }
        catch (Exception ex) { Log.Warn("Base de jeux Discord : copie locale illisible", ex); }
    }

    public bool NeedsRefresh => Updated == null || DateTime.Now - Updated > MaxAge;

    /// <summary>Télécharge la nouvelle version. En cas d'échec ou de format inattendu, la copie actuelle est gardée.</summary>
    public async Task<bool> RefreshAsync(CancellationToken ct = default)
    {
        if (!await _gate.WaitAsync(0, ct)) return false;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ZunClip");
            var bytes = await http.GetByteArrayAsync(Url, ct);
            var idx = Parse(new MemoryStream(bytes), out int games);
            if (games < 1000) throw new InvalidDataException($"seulement {games} jeux dans la réponse (format changé ?)");
            Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!);
            var tmp = CacheFile + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes, ct);
            File.Move(tmp, CacheFile, overwrite: true);
            _index = idx;
            Count = games;
            Updated = DateTime.Now;
            LastError = null;
            Log.Info($"Base de jeux Discord mise à jour : {games} jeux");
            Changed?.Invoke();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LastError = ex is HttpRequestException or TaskCanceledException ? "discord.com ne répond pas." : ex.Message;
            Log.Warn($"Base de jeux Discord : mise à jour impossible ({LastError}), la copie locale est gardée");
            Changed?.Invoke();
            return false;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Nom du jeu pour cet exécutable, ou null. Les noms ambigus exigent que la fin du chemin corresponde.</summary>
    public string? Find(string exePath)
    {
        var file = Path.GetFileName(exePath);
        if (!_index.TryGetValue(file, out var candidates)) return null;
        var path = exePath.Replace('\\', '/').ToLowerInvariant();
        // Correspondance la plus précise : le plus long suffixe de chemin (« binaries/win64/jeu.exe »)
        var best = candidates.Where(c => c.Suffix.Contains('/') && path.EndsWith("/" + c.Suffix, StringComparison.Ordinal))
            .OrderByDescending(c => c.Suffix.Length).FirstOrDefault();
        if (best.Name != null) return best.Name;
        if (Generic.Contains(file) || file.Length <= 6) return null;
        var names = candidates.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return names.Count == 1 ? names[0] : null;
    }

    /// <summary>
    /// Lecture tolérante : on ne garde que ce qui est compris (nom, exécutables Windows hors launchers).
    /// Format attendu : [{ "name": "...", "executables": [{ "os": "win32", "name": "dossier/jeu.exe", "is_launcher": false }] }].
    /// </summary>
    private static Dictionary<string, List<(string, string)>> Parse(Stream s, out int games)
    {
        var idx = new Dictionary<string, List<(string, string)>>(StringComparer.OrdinalIgnoreCase);
        games = 0;
        using var doc = JsonDocument.Parse(s);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return idx;
        foreach (var app in doc.RootElement.EnumerateArray())
        {
            if (app.ValueKind != JsonValueKind.Object) continue;
            if (!app.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String) continue;
            var name = n.GetString();
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (!app.TryGetProperty("executables", out var exes) || exes.ValueKind != JsonValueKind.Array) continue;
            bool any = false;
            foreach (var e in exes.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                if (e.TryGetProperty("os", out var os) && os.ValueKind == JsonValueKind.String && os.GetString() != "win32") continue;
                if (e.TryGetProperty("is_launcher", out var l) && l.ValueKind == JsonValueKind.True) continue;
                if (!e.TryGetProperty("name", out var en) || en.ValueKind != JsonValueKind.String) continue;
                var suffix = (en.GetString() ?? "").Trim().TrimStart('>').Replace('\\', '/').ToLowerInvariant().TrimStart('/');
                if (!suffix.EndsWith(".exe")) continue;
                var file = suffix[(suffix.LastIndexOf('/') + 1)..];
                if (!idx.TryGetValue(file, out var list)) idx[file] = list = new List<(string, string)>(1);
                list.Add((suffix, name.Trim()));
                any = true;
            }
            if (any) games++;
        }
        return idx;
    }
}
