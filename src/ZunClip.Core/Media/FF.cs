using System.Runtime.InteropServices;
using ZunClip.Core.Infrastructure;
using FFmpeg.AutoGen;

namespace ZunClip.Core.Media;

/// <summary>
/// Chargement des bibliothèques FFmpeg (build LGPL, DLL à côté de l'exe) et petites aides.
/// </summary>
public static unsafe class FF
{
    private static readonly object Gate = new();
    private static bool _loaded;
    private static av_log_set_callback_callback? _logCallback;   // gardé en vie pour le GC

    public static string Version { get; private set; } = "";

    public static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (_loaded) return;
            var dir = AppPaths.FfmpegBinDir;
            if (!File.Exists(Path.Combine(dir, "avcodec-62.dll")))
                throw new UserFacingException(
                    "Les composants FFmpeg sont introuvables. Réinstallez ZunClip ou replacez le dossier « ffmpeg » à côté de l'application.",
                    $"Dossier cherché : {dir}");
            ffmpeg.RootPath = dir;
            DynamicallyLoadedBindings.Initialize();
            Version = ffmpeg.av_version_info();
            ffmpeg.av_log_set_level(ffmpeg.AV_LOG_WARNING);
            _logCallback = OnLog;
            ffmpeg.av_log_set_callback(_logCallback);
            _loaded = true;
            Log.Info($"FFmpeg {Version} chargé depuis {dir}");
        }
    }

    private static void OnLog(void* avcl, int level, string format, byte* vl)
    {
        if (level > ffmpeg.av_log_get_level()) return;
        const int size = 1024;
        var buffer = stackalloc byte[size];
        int prefix = 1;
        ffmpeg.av_log_format_line(avcl, level, format, vl, buffer, size, &prefix);
        var line = Marshal.PtrToStringUTF8((IntPtr)buffer)?.TrimEnd();
        if (string.IsNullOrEmpty(line)) return;
        Log.Write(level <= ffmpeg.AV_LOG_ERROR ? LogLevel.Warn : LogLevel.Debug, "ffmpeg: " + line, null);
    }

    public static string ErrorText(int err)
    {
        const int size = 256;
        var buffer = stackalloc byte[size];
        ffmpeg.av_strerror(err, buffer, size);
        return Marshal.PtrToStringUTF8((IntPtr)buffer) ?? $"erreur {err}";
    }

    /// <summary>Lève une exception lisible si un appel FFmpeg a échoué.</summary>
    public static int Check(int ret, string what)
    {
        if (ret < 0) throw new InvalidOperationException($"{what} : {ErrorText(ret)} ({ret})");
        return ret;
    }

    public static readonly AVRational HnsTimeBase = new() { num = 1, den = 10_000_000 };

    public static long Rescale(long v, AVRational from, AVRational to) => ffmpeg.av_rescale_q(v, from, to);

    public static void SetOpt(void* obj, string key, string value)
    {
        int r = ffmpeg.av_opt_set(obj, key, value, ffmpeg.AV_OPT_SEARCH_CHILDREN);
        if (r < 0) Log.Debug($"Option FFmpeg ignorée {key}={value} : {ErrorText(r)}");
    }
}

/// <summary>
/// Paramètres d'un flux (vidéo ou audio) copiés hors de l'encodeur : permettent de créer
/// les pistes d'un fichier même après la fermeture de l'encodeur.
/// </summary>
public sealed unsafe class StreamInfo : IDisposable
{
    public AVCodecParameters* Parameters { get; private set; }
    public AVRational TimeBase { get; }
    public bool IsVideo { get; }
    public string Title { get; set; }
    public bool IsDefault { get; set; }
    /// <summary>Identifiant de la source audio (config) — vide pour la vidéo et le mix.</summary>
    public string SourceId { get; set; } = "";

    public StreamInfo(AVCodecContext* ctx, string title, bool isDefault)
    {
        Parameters = ffmpeg.avcodec_parameters_alloc();
        FF.Check(ffmpeg.avcodec_parameters_from_context(Parameters, ctx), "avcodec_parameters_from_context");
        TimeBase = ctx->time_base;
        IsVideo = ctx->codec_type == AVMediaType.AVMEDIA_TYPE_VIDEO;
        Title = title;
        IsDefault = isDefault;
    }

    public int Width => Parameters->width;
    public int Height => Parameters->height;
    public int SampleRate => Parameters->sample_rate;
    public string CodecName => ffmpeg.avcodec_get_name(Parameters->codec_id);

    public void Dispose()
    {
        if (Parameters != null)
        {
            var p = Parameters;
            ffmpeg.avcodec_parameters_free(&p);
            Parameters = null;
        }
        GC.SuppressFinalize(this);
    }

    ~StreamInfo() { Dispose(); }
}
