using System.Globalization;
using ZunClip.Core.Config;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;
using FFmpeg.AutoGen;

namespace ZunClip.Core.Audio;

/// <summary>
/// Traitement du micro par les filtres audio de FFmpeg (exécutés dans le processus, en temps réel) :
///  • suppression du bruit : RNNoise (filtre « arnndn ») si un modèle est présent, sinon débruiteur spectral « afftdn » ;
///  • noise gate (« agate ») avec seuil réglable ;
///  • compresseur (« acompressor »).
/// Les échantillons ressortent à la même position temporelle qu'en entrée : la latence du filtre ne décale pas la voix.
/// </summary>
public sealed unsafe class MicFilter : IDisposable
{
    private AVFilterGraph* _graph;
    private AVFilterContext* _src;
    private AVFilterContext* _sink;
    private AVFrame* _in;
    private AVFrame* _out;
    private long _inputSamples;     // échantillons envoyés au filtre
    private long _outputSamples;    // échantillons récupérés
    // File des segments d'entrée (position, nombre) pour replacer la sortie au bon endroit
    private readonly Queue<(long Pos, int Count)> _segments = new();
    private float[] _mono = new float[4096];
    private float[] _stereo = new float[8192];

    public string Description { get; }

    private MicFilter(string chain) { Description = chain; }

    /// <summary>Crée le filtre adapté aux réglages, ou null si aucun traitement n'est demandé.</summary>
    public static MicFilter? Create(AudioSourceConfig s)
    {
        var parts = new List<string>();
        if (s.NoiseSuppression)
        {
            var model = FindRnnoiseModel();
            parts.Add(model != null
                ? $"arnndn=m='{EscapePath(model)}':mix=0.9"
                : "afftdn=nr=18:nf=-42:tn=1:gs=8");
        }
        if (s.NoiseGate)
        {
            double thr = Math.Pow(10, Math.Clamp(s.GateThresholdDb, -80, -5) / 20);
            parts.Add($"agate=threshold={thr.ToString("0.000000", CultureInfo.InvariantCulture)}:ratio=10:attack=3:release=180:range=0.003");
        }
        if (s.Compressor) parts.Add("acompressor=threshold=0.1:ratio=3:attack=8:release=120:makeup=2.5:knee=4");
        if (parts.Count == 0) return null;
        FF.EnsureLoaded();
        var f = new MicFilter(string.Join(",", parts));
        try { f.Build(); return f; }
        catch (Exception ex)
        {
            Log.Warn($"Filtres micro indisponibles ({f.Description}) : le micro est enregistré sans traitement.", ex);
            f.Dispose();
            return null;
        }
    }

    /// <summary>Modèle RNNoise (.rnnn) optionnel, à déposer dans le dossier « modeles ».</summary>
    public static string? FindRnnoiseModel()
    {
        try
        {
            foreach (var dir in new[] { AppPaths.ModelsDir, Path.Combine(AppPaths.AppDir, "modeles") })
                if (Directory.Exists(dir))
                {
                    var f = Directory.GetFiles(dir, "*.rnnn").FirstOrDefault();
                    if (f != null) return f;
                }
        }
        catch { }
        return null;
    }

    private static string EscapePath(string p) => p.Replace("\\", "/").Replace(":", "\\\\:").Replace("'", "");

    private void Build()
    {
        _graph = ffmpeg.avfilter_graph_alloc();
        var abuffer = ffmpeg.avfilter_get_by_name("abuffer");
        var abuffersink = ffmpeg.avfilter_get_by_name("abuffersink");
        AVFilterContext* src, sink;
        FF.Check(ffmpeg.avfilter_graph_create_filter(&src, abuffer, "in", "time_base=1/48000:sample_rate=48000:sample_fmt=flt:channel_layout=mono", null, _graph), "abuffer");
        FF.Check(ffmpeg.avfilter_graph_create_filter(&sink, abuffersink, "out", null, null, _graph), "abuffersink");
        _src = src; _sink = sink;

        var outputs = ffmpeg.avfilter_inout_alloc();
        var inputs = ffmpeg.avfilter_inout_alloc();
        outputs->name = ffmpeg.av_strdup("in"); outputs->filter_ctx = _src; outputs->pad_idx = 0; outputs->next = null;
        inputs->name = ffmpeg.av_strdup("out"); inputs->filter_ctx = _sink; inputs->pad_idx = 0; inputs->next = null;
        string chain = Description + ",aformat=sample_fmts=flt:channel_layouts=mono:sample_rates=48000";
        int r = ffmpeg.avfilter_graph_parse_ptr(_graph, chain, &inputs, &outputs, null);
        ffmpeg.avfilter_inout_free(&inputs);
        ffmpeg.avfilter_inout_free(&outputs);
        FF.Check(r, "avfilter_graph_parse_ptr");
        FF.Check(ffmpeg.avfilter_graph_config(_graph, null), "avfilter_graph_config");
        _in = ffmpeg.av_frame_alloc();
        _out = ffmpeg.av_frame_alloc();
        Log.Info($"Filtres micro actifs : {Description}");
    }

    /// <summary>
    /// Traite un bloc stéréo placé à <paramref name="pos"/> ; appelle <paramref name="emit"/> avec les blocs
    /// filtrés (stéréo, voix dupliquée sur les deux canaux) et leur position d'origine.
    /// </summary>
    public void Process(long pos, ReadOnlySpan<float> stereo, CaptureStream.Sink emit)
    {
        int frames = stereo.Length / 2;
        if (frames == 0) return;
        if (_mono.Length < frames) _mono = new float[frames * 2];
        for (int i = 0; i < frames; i++) _mono[i] = (stereo[2 * i] + stereo[2 * i + 1]) * 0.5f;

        _in->nb_samples = frames;
        _in->format = (int)AVSampleFormat.AV_SAMPLE_FMT_FLT;
        _in->sample_rate = 48000;
        AVChannelLayout mono;
        ffmpeg.av_channel_layout_default(&mono, 1);
        _in->ch_layout = mono;
        _in->pts = _inputSamples;
        FF.Check(ffmpeg.av_frame_get_buffer(_in, 0), "av_frame_get_buffer");
        new ReadOnlySpan<float>(_mono, 0, frames).CopyTo(new Span<float>(_in->data[0], frames));
        _segments.Enqueue((pos, frames));
        _inputSamples += frames;
        int r = ffmpeg.av_buffersrc_add_frame_flags(_src, _in, 0);
        ffmpeg.av_frame_unref(_in);
        if (r < 0) return;

        while (ffmpeg.av_buffersink_get_frame(_sink, _out) >= 0)
        {
            int n = _out->nb_samples;
            var data = new ReadOnlySpan<float>(_out->data[0], n);
            int done = 0;
            // Chaque échantillon de sortie correspond à l'échantillon d'entrée de même rang.
            while (done < n && _segments.Count > 0)
            {
                var (segPos, segCount) = _segments.Peek();
                long consumedInSeg = _outputSamples - SegmentStartIndex();
                int take = (int)Math.Min(n - done, segCount - consumedInSeg);
                if (_stereo.Length < take * 2) _stereo = new float[take * 2];
                for (int i = 0; i < take; i++) { float v = data[done + i]; _stereo[2 * i] = v; _stereo[2 * i + 1] = v; }
                emit(segPos + consumedInSeg, _stereo.AsSpan(0, take * 2));
                done += take;
                _outputSamples += take;
                if (_outputSamples - SegmentStartIndex() >= segCount) { _segStart += segCount; _segments.Dequeue(); }
            }
            ffmpeg.av_frame_unref(_out);
        }
    }

    private long _segStart;
    private long SegmentStartIndex() => _segStart;

    public void Dispose()
    {
        if (_in != null) { var f = _in; ffmpeg.av_frame_free(&f); _in = null; }
        if (_out != null) { var f = _out; ffmpeg.av_frame_free(&f); _out = null; }
        if (_graph != null) { var g = _graph; ffmpeg.avfilter_graph_free(&g); _graph = null; }
    }
}
