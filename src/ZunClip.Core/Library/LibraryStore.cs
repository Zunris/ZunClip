using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using ZunClip.Core.Config;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;
using Microsoft.Data.Sqlite;

namespace ZunClip.Core.Library;

/// <summary>
/// Bibliothèque des clips : index SQLite local (bibliotheque.db) + fichiers sur disque.
/// Les fichiers restent la référence : l'index est reconstruit à partir du dossier si besoin,
/// les fichiers ajoutés ou supprimés à la main sont détectés (surveillance du dossier + nouvelle analyse au démarrage).
/// La corbeille est un dossier caché « .corbeille » sur le même disque (déplacement instantané, restauration possible).
/// </summary>
public sealed class LibraryStore : IDisposable
{
    public static readonly string[] VideoExtensions = { ".mp4", ".mkv", ".mov", ".webm", ".m4v", ".avi" };
    public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".webp", ".gif" };
    public const string TrashFolderName = ".corbeille";

    private readonly string _connString;
    private LibraryConfig _cfg;
    private FileSystemWatcher? _watcher;
    private readonly BlockingCollection<long> _thumbQueue = new();
    private readonly Thread _worker;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, DateTime> _pendingFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _pendingTimer;

    /// <summary>Un élément a été ajouté, modifié (miniature prête…) ou retiré : l'interface se met à jour.</summary>
    public event Action<string, long>? Changed;

    /// <summary>Extraction de l'icône d'un exe en PNG (fournie par l'application, qui a accès à System.Drawing).</summary>
    public static Func<string, string, bool>? IconExtractor { get; set; }

    public string RootFolder => _cfg.RootFolder;
    public string TrashFolder => Path.Combine(_cfg.RootFolder, TrashFolderName);

    public LibraryStore(LibraryConfig cfg, string? dbPath = null)
    {
        _cfg = cfg;
        _connString = new SqliteConnectionStringBuilder { DataSource = dbPath ?? AppPaths.LibraryDb, Cache = SqliteCacheMode.Shared, Pooling = true }.ToString();
        Directory.CreateDirectory(AppPaths.ThumbDir);
        CreateSchema();
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Miniatures", Priority = ThreadPriority.BelowNormal };
        _worker.Start();
        _pendingTimer = new Timer(_ => ProcessPendingFiles(), null, 2000, 2000);
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connString);
        c.Open();
        return c;
    }

    private void CreateSchema()
    {
        using var c = Open();
        Exec(c, "PRAGMA journal_mode=WAL;");
        Exec(c, @"CREATE TABLE IF NOT EXISTS media(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            path TEXT NOT NULL UNIQUE COLLATE NOCASE,
            kind TEXT NOT NULL,
            title TEXT NOT NULL DEFAULT '',
            game TEXT NOT NULL DEFAULT '',
            game_exe TEXT NOT NULL DEFAULT '',
            created INTEGER NOT NULL,
            duration REAL NOT NULL DEFAULT 0,
            size INTEGER NOT NULL DEFAULT 0,
            width INTEGER NOT NULL DEFAULT 0,
            height INTEGER NOT NULL DEFAULT 0,
            fps REAL NOT NULL DEFAULT 0,
            vcodec TEXT NOT NULL DEFAULT '',
            audio TEXT NOT NULL DEFAULT '[]',
            favorite INTEGER NOT NULL DEFAULT 0,
            tags TEXT NOT NULL DEFAULT '',
            note TEXT NOT NULL DEFAULT '',
            markers TEXT NOT NULL DEFAULT '[]',
            trashed INTEGER NULL,
            trash_path TEXT NULL,
            thumb TEXT NULL,
            probed INTEGER NOT NULL DEFAULT 0,
            playable INTEGER NOT NULL DEFAULT 0,
            proxy TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_media_game ON media(game);
        CREATE INDEX IF NOT EXISTS ix_media_created ON media(created);
        CREATE TABLE IF NOT EXISTS games(exe TEXT PRIMARY KEY COLLATE NOCASE, name TEXT NOT NULL, exe_path TEXT, icon TEXT);");
    }

    private static void Exec(SqliteConnection c, string sql, params (string, object?)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public void UpdateConfig(LibraryConfig cfg)
    {
        bool rootChanged = !string.Equals(cfg.RootFolder, _cfg.RootFolder, StringComparison.OrdinalIgnoreCase);
        _cfg = cfg;
        if (rootChanged) { StartWatching(); _ = Task.Run(Rescan); }
    }

    // ───────────────────────────── Ajout et analyse ─────────────────────────────

    /// <summary>Ajoute (ou met à jour) un fichier connu de l'application (clip sauvegardé, capture, export).</summary>
    public long Add(string path, string kind, string game, string gameExe, DateTime created, double duration = 0, IReadOnlyList<double>? markers = null, string? title = null)
    {
        path = Path.GetFullPath(path);
        long size = 0;
        try { size = new FileInfo(path).Length; } catch { }
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"INSERT INTO media(path, kind, title, game, game_exe, created, duration, size, markers)
            VALUES($p,$k,$t,$g,$e,$c,$d,$s,$m)
            ON CONFLICT(path) DO UPDATE SET size=$s, duration=CASE WHEN $d>0 THEN $d ELSE duration END, trashed=NULL, trash_path=NULL
            RETURNING id;";
        cmd.Parameters.AddWithValue("$p", path);
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$t", title ?? "");
        cmd.Parameters.AddWithValue("$g", game);
        cmd.Parameters.AddWithValue("$e", gameExe);
        cmd.Parameters.AddWithValue("$c", ToUnix(created));
        cmd.Parameters.AddWithValue("$d", duration);
        cmd.Parameters.AddWithValue("$s", size);
        cmd.Parameters.AddWithValue("$m", JsonSerializer.Serialize(markers ?? Array.Empty<double>()));
        long id = (long)cmd.ExecuteScalar()!;
        _pendingFiles.TryRemove(path, out _);
        _thumbQueue.Add(id);
        Changed?.Invoke("ajout", id);
        return id;
    }

    /// <summary>Mémorise un jeu (nom, exe, icône) pour l'affichage des dossiers par jeu.</summary>
    public void RememberGame(string name, string exe, string? exePath, string? launcherIcon = null)
    {
        if (string.IsNullOrEmpty(exe)) return;
        string? icon = null;
        // Icône du launcher (cache local de Steam) en priorité : plus belle que celle de l'exécutable
        if (!string.IsNullOrEmpty(launcherIcon) && File.Exists(launcherIcon))
        {
            var dst = Path.Combine(AppPaths.CacheDir, "icones", ClipNamingSafe(exe) + Path.GetExtension(launcherIcon).ToLowerInvariant());
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                if (!File.Exists(dst)) File.Copy(launcherIcon, dst);
                icon = dst;
            }
            catch (Exception ex) { Log.Debug($"Icône de {exe} : {ex.Message}"); }
        }
        if (icon == null && !string.IsNullOrEmpty(exePath) && IconExtractor != null)
        {
            var dst = Path.Combine(AppPaths.CacheDir, "icones", ClipNamingSafe(exe) + ".png");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                if (File.Exists(dst) || IconExtractor(exePath, dst)) icon = dst;
            }
            catch (Exception ex) { Log.Debug($"Icône de {exe} : {ex.Message}"); }
        }
        using var c = Open();
        Exec(c, "INSERT INTO games(exe, name, exe_path, icon) VALUES($e,$n,$p,$i) ON CONFLICT(exe) DO UPDATE SET name=$n, exe_path=COALESCE($p, exe_path), icon=COALESCE($i, icon);",
            ("$e", exe), ("$n", name), ("$p", exePath), ("$i", icon));
    }

    private static string ClipNamingSafe(string s) => string.Concat(s.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_'));

    /// <summary>
    /// Analyse complète du dossier : ajoute les fichiers inconnus, retire de l'index ceux qui ont disparu.
    /// </summary>
    public void Rescan()
    {
        try
        {
            var root = _cfg.RootFolder;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
            var known = new Dictionary<string, (long Id, bool Trashed, string? TrashPath)>(StringComparer.OrdinalIgnoreCase);
            using (var c = Open())
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT id, path, trashed, trash_path, kind FROM media";
                using var r = cmd.ExecuteReader();
                while (r.Read()) known[r.GetString(1)] = (r.GetInt64(0), !r.IsDBNull(2), r.IsDBNull(3) ? null : r.GetString(3));
            }
            int added = 0, removed = 0;
            foreach (var f in EnumerateMedia(root))
                if (!known.ContainsKey(f)) { if (AddDiscovered(f, "") > 0) added++; }
            // Fichiers disparus (supprimés à la main) — sauf les éléments importés situés hors du dossier s'ils existent toujours.
            using (var c = Open())
                foreach (var (path, info) in known)
                {
                    bool exists = info.Trashed ? File.Exists(info.TrashPath ?? "") : File.Exists(path);
                    if (!exists) { Exec(c, "DELETE FROM media WHERE id=$i", ("$i", info.Id)); removed++; }
                }
            // Miniatures manquantes
            using (var c = Open())
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT id FROM media WHERE probed=0 OR thumb IS NULL";
                using var r = cmd.ExecuteReader();
                while (r.Read()) _thumbQueue.Add(r.GetInt64(0));
            }
            if (added + removed > 0)
            {
                Log.Info($"Bibliothèque : {added} fichier(s) ajouté(s), {removed} retiré(s) de l'index");
                Changed?.Invoke("analyse", 0);
            }
        }
        catch (Exception ex) { Log.Warn("Analyse de la bibliothèque", ex); }
    }

    private static IEnumerable<string> EnumerateMedia(string root)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, MaxRecursionDepth = 4 };
        foreach (var f in Directory.EnumerateFiles(root, "*", opts))
        {
            if (f.Contains(Path.DirectorySeparatorChar + TrashFolderName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (f.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) continue;
            if (VideoExtensions.Contains(ext) || ImageExtensions.Contains(ext)) yield return Path.GetFullPath(f);
        }
    }

    /// <summary>Ajoute un fichier trouvé sur le disque : le jeu est déduit du dossier parent.</summary>
    private long AddDiscovered(string path, string kindOverride)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length == 0) return 0;
            var ext = fi.Extension.ToLowerInvariant();
            string kind = kindOverride != "" ? kindOverride : ImageExtensions.Contains(ext) ? "capture" : "clip";
            string game = GuessGame(path);
            return Add(path, kind, game, "", fi.CreationTime < fi.LastWriteTime ? fi.CreationTime : fi.LastWriteTime);
        }
        catch (Exception ex) { Log.Debug($"Ajout de {path} : {ex.Message}"); return 0; }
    }

    private string GuessGame(string path)
    {
        var dir = Path.GetDirectoryName(path) ?? "";
        var root = _cfg.RootFolder.TrimEnd('\\', '/');
        if (string.Equals(dir.TrimEnd('\\', '/'), root, StringComparison.OrdinalIgnoreCase))
        {
            // Pas de sous-dossier : on tente le préfixe du nom (« Valorant_2026-… »)
            var name = Path.GetFileNameWithoutExtension(path);
            int us = name.IndexOf('_');
            return us > 0 ? name[..us] : "Bureau";
        }
        var parent = Path.GetFileName(dir);
        // ShadowPlay / Medal rangent parfois dans « Jeu\Clips » ou « Clips\Jeu »
        if (parent.Equals("Clips", StringComparison.OrdinalIgnoreCase) || parent.Equals("Screenshots", StringComparison.OrdinalIgnoreCase))
            parent = Path.GetFileName(Path.GetDirectoryName(dir) ?? "") ?? parent;
        return parent;
    }

    // ───────────────────────────── Surveillance du dossier ─────────────────────────────

    public void StartWatching()
    {
        _watcher?.Dispose();
        _watcher = null;
        var root = _cfg.RootFolder;
        if (string.IsNullOrEmpty(root)) return;
        try
        {
            Directory.CreateDirectory(root);
            _watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite, InternalBufferSize = 64 * 1024 };
            _watcher.Created += (_, e) => Queue(e.FullPath);
            _watcher.Renamed += (_, e) => { OnRemoved(e.OldFullPath); Queue(e.FullPath); };
            _watcher.Deleted += (_, e) => OnRemoved(e.FullPath);
            _watcher.Error += (_, e) => { Log.Debug("Surveillance de la bibliothèque saturée : nouvelle analyse"); Task.Run(Rescan); };
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) { Log.Warn($"Impossible de surveiller le dossier {root}", ex); }
    }

    private void Queue(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (!VideoExtensions.Contains(ext) && !ImageExtensions.Contains(ext)) return;
        if (path.Contains(Path.DirectorySeparatorChar + TrashFolderName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
        _pendingFiles[path] = DateTime.UtcNow;
    }

    /// <summary>Les fichiers copiés à la main sont ajoutés une fois stables (taille inchangée depuis 3 s).</summary>
    private void ProcessPendingFiles()
    {
        foreach (var (path, since) in _pendingFiles)
        {
            if (DateTime.UtcNow - since < TimeSpan.FromSeconds(3)) continue;
            _pendingFiles.TryRemove(path, out _);
            if (FindByPath(path) != null) continue;
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            catch { _pendingFiles[path] = DateTime.UtcNow; continue; } // encore en cours d'écriture
            AddDiscovered(path, "");
        }
    }

    private void OnRemoved(string path)
    {
        var item = FindByPath(path);
        if (item == null || item.Trashed != null) return;
        using var c = Open();
        Exec(c, "DELETE FROM media WHERE id=$i", ("$i", item.Id));
        Changed?.Invoke("retrait", item.Id);
    }

    // ───────────────────────────── Lecture ─────────────────────────────

    public MediaItem? Get(long id) => QueryRaw("WHERE id=$x", ("$x", id)).FirstOrDefault();
    public MediaItem? FindByPath(string path) => QueryRaw("WHERE path=$x", ("$x", Path.GetFullPath(path))).FirstOrDefault();

    public List<MediaItem> Query(LibraryQuery q)
    {
        var where = new List<string> { q.Trash ? "trashed IS NOT NULL" : "trashed IS NULL" };
        var args = new List<(string, object?)>();
        if (!string.IsNullOrWhiteSpace(q.Game)) { where.Add("game=$g"); args.Add(("$g", q.Game)); }
        if (!string.IsNullOrWhiteSpace(q.Kind)) { where.Add("kind=$k"); args.Add(("$k", q.Kind)); }
        if (q.FavoritesOnly) where.Add("favorite=1");
        if (!string.IsNullOrWhiteSpace(q.Tag)) { where.Add("(',' || tags || ',') LIKE $t"); args.Add(("$t", "%," + q.Tag.Trim() + ",%")); }
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            int i = 0;
            foreach (var word in q.Search.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string n = "$s" + i++;
                where.Add($"(title LIKE {n} OR game LIKE {n} OR tags LIKE {n} OR note LIKE {n} OR path LIKE {n})");
                args.Add((n, "%" + word + "%"));
            }
        }
        string order = q.Sort switch
        {
            "duree" => "duration",
            "taille" => "size",
            "jeu" => "game COLLATE NOCASE",
            "nom" => "CASE WHEN title<>'' THEN title ELSE path END COLLATE NOCASE",
            _ => "created",
        };
        return QueryRaw("WHERE " + string.Join(" AND ", where) + $" ORDER BY {order} {(q.Descending ? "DESC" : "ASC")}, id DESC", args.ToArray());
    }

    private List<MediaItem> QueryRaw(string tail, params (string, object?)[] args)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id,path,kind,title,game,game_exe,created,duration,size,width,height,fps,vcodec,audio,favorite,tags,note,markers,trashed,trash_path,thumb,probed,playable,proxy FROM media " + tail;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        using var r = cmd.ExecuteReader();
        var list = new List<MediaItem>();
        while (r.Read())
        {
            list.Add(new MediaItem
            {
                Id = r.GetInt64(0), Path = r.GetString(1), Kind = r.GetString(2), Title = r.GetString(3), Game = r.GetString(4),
                GameExe = r.GetString(5), Created = FromUnix(r.GetInt64(6)), Duration = r.GetDouble(7), Size = r.GetInt64(8),
                Width = r.GetInt32(9), Height = r.GetInt32(10), Fps = r.GetDouble(11), VideoCodec = r.GetString(12),
                AudioTracks = SafeJson<List<string>>(r.GetString(13)) ?? new(), Favorite = r.GetInt32(14) != 0,
                Tags = r.GetString(15).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                Note = r.GetString(16), Markers = SafeJson<List<double>>(r.GetString(17)) ?? new(),
                Trashed = r.IsDBNull(18) ? null : FromUnix(r.GetInt64(18)), TrashPath = r.IsDBNull(19) ? null : r.GetString(19),
                Thumb = r.IsDBNull(20) ? null : r.GetString(20), Probed = r.GetInt32(21) != 0, Playable = r.GetInt32(22) != 0,
                Proxy = r.IsDBNull(23) ? null : r.GetString(23),
            });
        }
        return list;
    }

    private static T? SafeJson<T>(string s) { try { return JsonSerializer.Deserialize<T>(s); } catch { return default; } }

    public List<string> AllTags()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT tags FROM media WHERE tags<>'' AND trashed IS NULL";
        using var r = cmd.ExecuteReader();
        var set = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        while (r.Read()) foreach (var t in r.GetString(0).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) set.Add(t);
        return set.ToList();
    }

    public LibraryUsage Usage()
    {
        using var c = Open();
        var games = new List<GameUsage>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = @"SELECT m.game, MAX(m.game_exe), COUNT(*), SUM(m.size), MAX(g.icon) FROM media m
                LEFT JOIN games g ON g.exe = m.game_exe OR (m.game_exe='' AND g.name = m.game)
                WHERE m.trashed IS NULL GROUP BY m.game ORDER BY MAX(m.created) DESC";
            using var r = cmd.ExecuteReader();
            while (r.Read()) games.Add(new GameUsage(r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1), r.GetInt32(2), r.IsDBNull(3) ? 0 : r.GetInt64(3), r.IsDBNull(4) ? null : r.GetString(4)));
        }
        long trashBytes = 0; int trashCount = 0;
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*), COALESCE(SUM(size),0) FROM media WHERE trashed IS NOT NULL";
            using var r = cmd.ExecuteReader();
            if (r.Read()) { trashCount = r.GetInt32(0); trashBytes = r.GetInt64(1); }
        }
        long free = 0, total = 0;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(_cfg.RootFolder));
            if (root != null) { var d = new DriveInfo(root); free = d.AvailableFreeSpace; total = d.TotalSize; }
        }
        catch { }
        return new LibraryUsage(games.Sum(g => g.Bytes), trashBytes, games.Sum(g => g.Count), trashCount, games, free, total);
    }

    // ───────────────────────────── Modifications ─────────────────────────────

    public void SetFavorite(long id, bool fav) => Update(id, "favorite=$v", fav ? 1 : 0);
    public void SetNote(long id, string note) => Update(id, "note=$v", note.Trim());
    public void SetTags(long id, IEnumerable<string> tags) =>
        Update(id, "tags=$v", string.Join(",", tags.Select(t => t.Replace(",", " ").Trim()).Where(t => t != "").Distinct(StringComparer.CurrentCultureIgnoreCase)));
    public void SetTitle(long id, string title) => Update(id, "title=$v", title.Trim());
    public void SetMarkers(long id, IEnumerable<double> markers) => Update(id, "markers=$v", JsonSerializer.Serialize(markers.OrderBy(m => m)));

    private void Update(long id, string set, object value)
    {
        using var c = Open();
        Exec(c, $"UPDATE media SET {set} WHERE id=$i", ("$v", value), ("$i", id));
        Changed?.Invoke("modif", id);
    }

    /// <summary>Renomme le fichier sur le disque (même dossier). Renvoie le nouveau chemin.</summary>
    public string Rename(long id, string newName)
    {
        var item = Get(id) ?? throw new UserFacingException("Ce clip n'existe plus.");
        if (item.Trashed != null) throw new UserFacingException("Restaurez le clip avant de le renommer.");
        var clean = Games.ClipNaming.Sanitize(Path.GetFileNameWithoutExtension(newName.Trim()));
        if (clean.Length == 0) throw new UserFacingException("Le nom est vide.");
        var dst = Path.Combine(Path.GetDirectoryName(item.Path)!, clean + Path.GetExtension(item.Path));
        if (string.Equals(dst, item.Path, StringComparison.OrdinalIgnoreCase) && dst == item.Path) return dst;
        if (File.Exists(dst) && !string.Equals(dst, item.Path, StringComparison.OrdinalIgnoreCase))
            throw new UserFacingException($"Un fichier « {Path.GetFileName(dst)} » existe déjà dans ce dossier.");
        try { File.Move(item.Path, dst); }
        catch (IOException ex) { throw new UserFacingException("Impossible de renommer : le fichier est peut-être ouvert dans un autre logiciel.", ex.Message, ex); }
        using var c = Open();
        Exec(c, "UPDATE media SET path=$p, title='' WHERE id=$i", ("$p", dst), ("$i", id));
        Changed?.Invoke("modif", id);
        return dst;
    }

    /// <summary>Met le fichier à la corbeille (dossier caché sur le même disque).</summary>
    public void Trash(long id)
    {
        var item = Get(id);
        if (item == null || item.Trashed != null) return;
        string trashPath = item.Path;
        // Les fichiers hors du dossier (imports) sont simplement marqués : on ne déplace pas les dossiers d'autres logiciels.
        if (IsInsideRoot(item.Path) && File.Exists(item.Path))
        {
            Directory.CreateDirectory(TrashFolder);
            try { File.SetAttributes(TrashFolder, File.GetAttributes(TrashFolder) | FileAttributes.Hidden); } catch { }
            trashPath = Path.Combine(TrashFolder, $"{id}_{Path.GetFileName(item.Path)}");
            try { File.Move(item.Path, trashPath, true); }
            catch (IOException ex) { throw new UserFacingException("Impossible de mettre ce clip à la corbeille : il est peut-être ouvert dans un autre logiciel.", ex.Message, ex); }
        }
        using var c = Open();
        Exec(c, "UPDATE media SET trashed=$t, trash_path=$p WHERE id=$i", ("$t", ToUnix(DateTime.Now)), ("$p", trashPath), ("$i", id));
        Changed?.Invoke("corbeille", id);
    }

    public void Restore(long id)
    {
        var item = Get(id);
        if (item?.Trashed == null) return;
        if (item.TrashPath != null && !string.Equals(item.TrashPath, item.Path, StringComparison.OrdinalIgnoreCase) && File.Exists(item.TrashPath))
        {
            var dst = item.Path;
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            if (File.Exists(dst)) dst = Path.Combine(Path.GetDirectoryName(dst)!, Path.GetFileNameWithoutExtension(dst) + " (restauré)" + Path.GetExtension(dst));
            File.Move(item.TrashPath, dst);
            using var c2 = Open();
            Exec(c2, "UPDATE media SET path=$p WHERE id=$i", ("$p", dst), ("$i", id));
        }
        using var c = Open();
        Exec(c, "UPDATE media SET trashed=NULL, trash_path=NULL WHERE id=$i", ("$i", id));
        Changed?.Invoke("restauration", id);
    }

    /// <summary>Suppression définitive (fichier + miniature + index).</summary>
    public void DeleteForever(long id)
    {
        var item = Get(id);
        if (item == null) return;
        var file = item.Trashed != null ? item.TrashPath ?? item.Path : item.Path;
        // Un import hors du dossier n'est jamais supprimé du disque : on l'oublie seulement.
        if (IsInsideRoot(item.Path) || (item.TrashPath != null && IsInsideRoot(item.TrashPath)))
            try { if (File.Exists(file)) File.Delete(file); }
            catch (IOException ex) { throw new UserFacingException("Impossible de supprimer ce fichier : il est peut-être ouvert.", ex.Message, ex); }
        foreach (var extra in new[] { item.Thumb, item.Proxy })
            try { if (extra != null && File.Exists(extra)) File.Delete(extra); } catch { }
        using var c = Open();
        Exec(c, "DELETE FROM media WHERE id=$i", ("$i", id));
        Changed?.Invoke("suppression", id);
    }

    public int EmptyTrash()
    {
        var items = Query(new LibraryQuery { Trash = true });
        foreach (var i in items) { try { DeleteForever(i.Id); } catch (Exception ex) { Log.Warn($"Corbeille : {ex.Message}"); } }
        return items.Count;
    }

    private bool IsInsideRoot(string path)
    {
        var root = Path.GetFullPath(_cfg.RootFolder).TrimEnd('\\') + "\\";
        return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    // ───────────────────────────── Nettoyage automatique ─────────────────────────────

    /// <summary>
    /// Nettoyage selon les réglages : clips plus vieux que N jours, puis les plus anciens tant que le dossier
    /// dépasse la taille maximale. Les favoris ne sont JAMAIS touchés. La corbeille est vidée après <paramref name="trashDays"/> jours,
    /// et en priorité quand la taille maximale est dépassée. Renvoie le nombre d'éléments traités.
    /// </summary>
    public int AutoCleanup(int trashDays = 14)
    {
        int n = 0;
        try
        {
            var now = DateTime.Now;
            foreach (var t in Query(new LibraryQuery { Trash = true }))
                if (t.Trashed != null && now - t.Trashed.Value > TimeSpan.FromDays(trashDays)) { DeleteForever(t.Id); n++; }

            var all = Query(new LibraryQuery { Sort = "date", Descending = false });
            if (_cfg.AutoDeleteDays > 0)
                foreach (var i in all.Where(i => !i.Favorite && i.Kind != "import" && now - i.Created > TimeSpan.FromDays(_cfg.AutoDeleteDays)).ToList())
                { Trash(i.Id); n++; }

            if (_cfg.MaxSizeGb > 0)
            {
                long max = (long)(_cfg.MaxSizeGb * 1024 * 1024 * 1024);
                var usage = Usage();
                long total = usage.TotalBytes + usage.TrashBytes;
                // 1) vider la corbeille, du plus ancien au plus récent
                foreach (var t in Query(new LibraryQuery { Trash = true }).OrderBy(t => t.Trashed))
                {
                    if (total <= max) break;
                    DeleteForever(t.Id); total -= t.Size; n++;
                }
                // 2) supprimer définitivement les plus anciens non favoris (la corbeille ne libérerait pas d'espace)
                foreach (var i in Query(new LibraryQuery { Sort = "date", Descending = false }).Where(i => !i.Favorite && i.Kind != "import"))
                {
                    if (total <= max) break;
                    DeleteForever(i.Id); total -= i.Size; n++;
                }
            }
            if (n > 0) Log.Info($"Nettoyage automatique : {n} élément(s)");
        }
        catch (Exception ex) { Log.Warn("Nettoyage automatique", ex); }
        return n;
    }

    // ───────────────────────────── Import ─────────────────────────────

    /// <summary>Dossiers habituels d'autres logiciels de clips, s'ils existent.</summary>
    public static List<(string Name, string Path)> DetectImportSources()
    {
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new List<(string, string)>
        {
            ("Medal", Path.Combine(videos, "Medal")),
            ("Medal", Path.Combine(home, "Medal", "Clips")),
            ("NVIDIA ShadowPlay / NVIDIA App", Path.Combine(videos, "NVIDIA")),
            ("NVIDIA ShadowPlay / NVIDIA App", videos),
            ("SteelSeries Moments", Path.Combine(videos, "SteelSeries Moments")),
            ("Xbox Game Bar", Path.Combine(videos, "Captures")),
            ("OBS Studio", videos),
        };
        return candidates.Where(c => Directory.Exists(c.Item2)).DistinctBy(c => c.Item1).ToList();
    }

    /// <summary>
    /// Importe un dossier : les vidéos et images sont indexées SANS être déplacées (option : copiées dans la bibliothèque).
    /// </summary>
    public int Import(string folder, bool copy, IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder)) throw new UserFacingException("Ce dossier n'existe pas.");
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 };
        var files = Directory.EnumerateFiles(folder, "*", opts)
            .Where(f => VideoExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()) || ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .Where(f => !IsInsideRoot(f)).ToList();
        int done = 0, added = 0;
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            if (FindByPath(f) == null)
            {
                string game = Path.GetFileName(Path.GetDirectoryName(f)) ?? "Importé";
                if (string.Equals(Path.GetFullPath(Path.GetDirectoryName(f)!), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)) game = "Importé";
                var fi = new FileInfo(f);
                string path = f;
                if (copy)
                {
                    var dir = _cfg.FolderPerGame ? Path.Combine(_cfg.RootFolder, Games.ClipNaming.Sanitize(game)) : _cfg.RootFolder;
                    Directory.CreateDirectory(dir);
                    path = Path.Combine(dir, fi.Name);
                    if (!File.Exists(path)) File.Copy(f, path);
                }
                bool image = ImageExtensions.Contains(fi.Extension.ToLowerInvariant());
                Add(path, copy ? (image ? "capture" : "clip") : "import", game, "", fi.LastWriteTime);
                added++;
            }
            progress?.Report((++done, files.Count));
        }
        Log.Info($"Import de {folder} : {added} fichier(s)");
        return added;
    }

    // ───────────────────────────── Analyse (ffprobe) et miniatures ─────────────────────────────

    private void WorkerLoop()
    {
        try
        {
            foreach (var id in _thumbQueue.GetConsumingEnumerable(_cts.Token))
            {
                try { ProbeAndThumb(id); }
                catch (Exception ex) { Log.Debug($"Miniature {id} : {ex.Message}"); }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void ProbeAndThumb(long id)
    {
        var item = Get(id);
        if (item == null) return;
        var file = item.Trashed != null ? item.TrashPath ?? item.Path : item.Path;
        if (!File.Exists(file)) return;
        using var c = Open();

        if (!item.Probed)
        {
            var r = FfmpegProcess.RunAsync(new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", file }, exe: "ffprobe", lowPriority: true).GetAwaiter().GetResult();
            if (r.Ok)
            {
                var info = ParseProbe(r.StdOut);
                bool playable = info.Image || IsPlayable(Path.GetExtension(file), info.VCodec, info.AudioCodecs);
                Exec(c, "UPDATE media SET duration=$d, width=$w, height=$h, fps=$f, vcodec=$v, audio=$a, size=$s, probed=1, playable=$p WHERE id=$i",
                    ("$d", info.Duration), ("$w", info.Width), ("$h", info.Height), ("$f", info.Fps), ("$v", info.VCodec),
                    ("$a", JsonSerializer.Serialize(info.AudioTitles)), ("$s", new FileInfo(file).Length), ("$p", playable ? 1 : 0), ("$i", id));
                item.Duration = info.Duration;
            }
            else Exec(c, "UPDATE media SET probed=1 WHERE id=$i", ("$i", id));
        }

        if (item.Thumb == null || !File.Exists(item.Thumb))
        {
            var thumb = Path.Combine(AppPaths.ThumbDir, $"{id}.jpg");
            string[] args = item.IsImage || ImageExtensions.Contains(Path.GetExtension(file).ToLowerInvariant())
                ? new[] { "-y", "-v", "error", "-i", file, "-frames:v", "1", "-vf", "scale=480:-2", "-q:v", "4", thumb }
                : new[] { "-y", "-v", "error", "-ss", FfmpegProcess.Inv(Math.Min(item.Duration * 0.4, Math.Max(0, item.Duration - 0.5))), "-i", file, "-frames:v", "1",
                          "-vf", "scale=480:-2", "-q:v", "4", thumb };
            var r = FfmpegProcess.RunAsync(args, lowPriority: true).GetAwaiter().GetResult();
            if (r.Ok && File.Exists(thumb)) Exec(c, "UPDATE media SET thumb=$t WHERE id=$i", ("$t", thumb), ("$i", id));
        }
        Changed?.Invoke("miniature", id);
    }

    /// <summary>Le lecteur intégré (Chromium) lit MP4/MOV/WebM en H.264, VP9, AV1 (et HEVC si le matériel le permet).</summary>
    public static bool IsPlayable(string ext, string vcodec, IEnumerable<string> audioCodecs)
    {
        ext = ext.ToLowerInvariant();
        bool container = ext is ".mp4" or ".m4v" or ".mov" or ".webm";
        bool video = vcodec is "h264" or "vp9" or "vp8" or "av1";
        bool audio = audioCodecs.All(a => a is "aac" or "opus" or "mp3" or "flac" or "vorbis");
        return container && video && audio;
    }

    public sealed record ProbeInfo(double Duration, int Width, int Height, double Fps, string VCodec, List<string> AudioTitles, List<string> AudioCodecs, bool Image);

    public static ProbeInfo ParseProbe(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        double duration = 0;
        if (root.TryGetProperty("format", out var fmt) && fmt.TryGetProperty("duration", out var d))
            double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
        int w = 0, h = 0; double fps = 0; string vcodec = ""; bool image = false;
        var titles = new List<string>(); var acodecs = new List<string>();
        if (root.TryGetProperty("streams", out var streams))
            foreach (var s in streams.EnumerateArray())
            {
                var type = s.GetProperty("codec_type").GetString();
                var codec = s.TryGetProperty("codec_name", out var cn) ? cn.GetString() ?? "" : "";
                if (type == "video" && vcodec == "")
                {
                    vcodec = codec;
                    w = s.TryGetProperty("width", out var ww) ? ww.GetInt32() : 0;
                    h = s.TryGetProperty("height", out var hh) ? hh.GetInt32() : 0;
                    if (s.TryGetProperty("avg_frame_rate", out var fr) || s.TryGetProperty("r_frame_rate", out fr)) fps = ParseRate(fr.GetString());
                    image = codec is "png" or "mjpeg" or "webp" or "gif" && duration < 0.1;
                }
                else if (type == "audio")
                {
                    acodecs.Add(codec);
                    string title = s.TryGetProperty("tags", out var tags) && (tags.TryGetProperty("title", out var t) || tags.TryGetProperty("handler_name", out t)) ? t.GetString() ?? "" : "";
                    if (title is "SoundHandler" or "") title = $"Piste {titles.Count + 1}";
                    titles.Add(title);
                }
            }
        return new ProbeInfo(duration, w, h, fps, vcodec, titles, acodecs, image);
    }

    private static double ParseRate(string? s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        var p = s.Split('/');
        if (p.Length == 2 && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var a) && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && b > 0)
            return Math.Round(a / b, 2);
        return 0;
    }

    /// <summary>Redemande l'analyse et la miniature d'un élément (après modification du fichier).</summary>
    public void Refresh(long id)
    {
        using var c = Open();
        Exec(c, "UPDATE media SET probed=0, thumb=NULL WHERE id=$i", ("$i", id));
        _thumbQueue.Add(id);
    }

    public void SetProxy(long id, string? proxy) => Update(id, "proxy=$v", (object?)proxy ?? DBNull.Value);

    private static long ToUnix(DateTime t) => new DateTimeOffset(t).ToUnixTimeMilliseconds();
    private static DateTime FromUnix(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;

    public void Dispose()
    {
        _cts.Cancel();
        _watcher?.Dispose();
        _pendingTimer.Dispose();
        _thumbQueue.CompleteAdding();
        _worker.Join(2000);
        SqliteConnection.ClearAllPools();
    }
}
