using ZunClip.Core.Encoders;
using ZunClip.Core.Export;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Library;
using ZunClip.Core.Recording;

namespace ZunClip.App;

/// <summary>Objets envoyés à l'interface (noms courts, valeurs prêtes à afficher).</summary>
public static class Dto
{
    public const string AppHost = "app.zunclip";
    public const string ClipsHost = "clips.zunclip";
    public const string CacheHost = "cache.zunclip";
    public const string ExtHost = "ext.zunclip";

    /// <summary>Adresse d'un fichier pour le lecteur intégré (dossier de la bibliothèque, cache, ou autre emplacement).</summary>
    public static string? FileUrl(string? path, string libraryRoot, long id = 0)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var full = Path.GetFullPath(path);
        string? rel = Relative(full, libraryRoot);
        if (rel != null) return $"https://{ClipsHost}/{Encode(rel)}";
        rel = Relative(full, AppPaths.CacheDir);
        if (rel != null) return $"https://{CacheHost}/{Encode(rel)}";
        return $"https://{ExtHost}/{id}/{Uri.EscapeDataString(Path.GetFileName(full))}";
    }

    private static string? Relative(string full, string root)
    {
        if (string.IsNullOrEmpty(root)) return null;
        var r = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        return full.StartsWith(r, StringComparison.OrdinalIgnoreCase) ? full[r.Length..] : null;
    }

    private static string Encode(string rel) => string.Join('/', rel.Split('\\').Select(Uri.EscapeDataString));

    public static object Media(MediaItem m, string root)
    {
        string file = m.Trashed != null ? m.TrashPath ?? m.Path : m.Path;
        string? play = m.Playable ? FileUrl(file, root, m.Id) : m.Proxy != null && File.Exists(m.Proxy) ? FileUrl(m.Proxy, root, m.Id) : null;
        return new
        {
            m.Id,
            m.Path,
            name = Path.GetFileNameWithoutExtension(m.Path),
            ext = Path.GetExtension(m.Path).TrimStart('.').ToLowerInvariant(),
            m.Kind,
            m.Title,
            game = string.IsNullOrEmpty(m.Game) ? "Bureau" : m.Game,
            m.GameExe,
            created = m.Created.ToString("o"),
            m.Duration,
            m.Size,
            m.Width,
            m.Height,
            m.Fps,
            vcodec = m.VideoCodec,
            audio = m.AudioTracks,
            m.Favorite,
            m.Tags,
            m.Note,
            m.Markers,
            trashed = m.Trashed?.ToString("o"),
            thumb = FileUrl(m.Thumb, root, m.Id),
            url = play,
            image = m.IsImage ? FileUrl(file, root, m.Id) : null,
            m.Probed,
            m.Playable,
        };
    }

    public static object Job(ExportJob j) => new
    {
        j.Id,
        j.Title,
        preset = j.Request.Preset.Name,
        status = j.Status.ToString(),
        progress = Math.Round(j.Progress, 3),
        j.Error,
        j.Warning,
        outputs = j.Outputs,
        bytes = j.OutputBytes,
        estimated = (long)j.EstimatedBytes,
        remaining = j.Remaining?.TotalSeconds,
        created = j.Created.ToString("o"),
    };

    public static object Encoder(EncoderInfo e) => new { e.Name, e.Label, codec = e.Codec.ToString(), hw = e.IsHardware, e.Vendor };

    public static object Stats(EngineStats s) => new
    {
        state = s.State.ToString(),
        s.Source,
        s.Encoder,
        s.Width,
        s.Height,
        s.Fps,
        captureFps = Math.Round(s.CaptureFps, 1),
        frameMs = Math.Round(s.AvgFrameMs, 2),
        s.FramesEncoded,
        s.FramesDuplicated,
        s.FramesSkipped,
        buffer = Math.Round(s.BufferAvailable.TotalSeconds, 1),
        bufferTarget = s.BufferTarget.TotalSeconds,
        bufferBytes = s.BufferBytes,
        storage = s.BufferStorage,
        recording = s.Recording,
        recordingSeconds = Math.Round(s.RecordingElapsed.TotalSeconds),
        recordingBytes = s.RecordingBytes,
        s.Game,
        audioTracks = s.AudioTracks,
        cpu = Math.Round(s.ProcessCpuPercent, 1),
        memory = s.ProcessMemoryBytes,
        micMuted = ZunClip.Core.Audio.AudioEngine.MicMutedByHotkey,
    };

    public static string FormatDuration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }
}
