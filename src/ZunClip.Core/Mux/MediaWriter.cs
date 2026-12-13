using System.Buffers;
using ZunClip.Core.Buffer;
using ZunClip.Core.Encoders;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;
using FFmpeg.AutoGen;

namespace ZunClip.Core.Mux;

/// <summary>
/// Écriture d'un fichier vidéo (MKV par défaut) à partir de paquets déjà compressés : aucun réencodage.
/// Utilisé pour les clips (depuis un instantané du buffer) et pour l'enregistrement long (en direct).
/// </summary>
public sealed unsafe class MediaWriter : IDisposable
{
    private AVFormatContext* _fmt;
    private readonly AVStream*[] _streams;
    private readonly IReadOnlyList<StreamInfo> _infos;
    private AVPacket* _pkt;
    private readonly long _offsetHns;
    private readonly long[] _lastDts;
    private bool _headerWritten, _closed;
    private byte[] _scratch = Array.Empty<byte>();
    public string Path { get; }
    public long BytesWritten => _fmt != null && _fmt->pb != null ? ffmpeg.avio_tell(_fmt->pb) : 0;

    /// <param name="offsetHns">Instant (relatif à la session) qui devient le temps 0 du fichier.</param>
    /// <param name="live">Fichier écrit en continu : en-têtes vidés régulièrement pour survivre à un plantage.</param>
    public MediaWriter(string path, IReadOnlyList<StreamInfo> streams, long offsetHns, bool live, IReadOnlyDictionary<string, string>? metadata = null)
    {
        FF.EnsureLoaded();
        Path = path;
        _infos = streams;
        _offsetHns = offsetHns;
        _streams = new AVStream*[streams.Count];
        _lastDts = Enumerable.Repeat(long.MinValue, streams.Count).ToArray();
        string format = System.IO.Path.GetExtension(path).ToLowerInvariant() switch { ".mp4" => "mp4", ".mov" => "mov", _ => "matroska" };
        AVFormatContext* fmt = null;
        FF.Check(ffmpeg.avformat_alloc_output_context2(&fmt, null, format, path), "Création du conteneur");
        _fmt = fmt;
        for (int i = 0; i < streams.Count; i++)
        {
            var st = ffmpeg.avformat_new_stream(_fmt, null);
            FF.Check(ffmpeg.avcodec_parameters_copy(st->codecpar, streams[i].Parameters), "Copie des paramètres de flux");
            st->codecpar->codec_tag = 0;
            st->time_base = streams[i].TimeBase;
            if (!string.IsNullOrEmpty(streams[i].Title)) ffmpeg.av_dict_set(&st->metadata, "title", streams[i].Title, 0);
            if (!string.IsNullOrEmpty(streams[i].Title)) ffmpeg.av_dict_set(&st->metadata, "handler_name", streams[i].Title, 0);
            st->disposition = streams[i].IsDefault ? ffmpeg.AV_DISPOSITION_DEFAULT : 0;
            _streams[i] = st;
        }
        ffmpeg.av_dict_set(&_fmt->metadata, "encoder", "ZunClip", 0);
        if (metadata != null) foreach (var kv in metadata) ffmpeg.av_dict_set(&_fmt->metadata, kv.Key, kv.Value, 0);

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        int r = ffmpeg.avio_open(&_fmt->pb, path, ffmpeg.AVIO_FLAG_WRITE);
        if (r < 0) throw new UserFacingException($"Impossible de créer le fichier « {path} ». Vérifiez que le dossier existe et qu'il reste de la place sur le disque.", FF.ErrorText(r));
        AVDictionary* opts = null;
        if (format == "matroska")
        {
            ffmpeg.av_dict_set(&opts, "cluster_time_limit", live ? "1000" : "5000", 0);
            ffmpeg.av_dict_set(&opts, "reserve_index_space", live ? "262144" : "0", 0);
        }
        if (format is "mp4" or "mov") ffmpeg.av_dict_set(&opts, "movflags", "+faststart", 0);
        if (live) _fmt->flush_packets = 1;
        r = ffmpeg.avformat_write_header(_fmt, &opts);
        ffmpeg.av_dict_free(&opts);
        FF.Check(r, "Écriture de l'en-tête");
        _headerWritten = true;
        _pkt = ffmpeg.av_packet_alloc();
    }

    /// <summary>Écrit un paquet. Les paquets antérieurs au début du fichier sont ignorés.</summary>
    public void Write(EncodedPacket p, ReadOnlySpan<byte> data)
    {
        if (_closed) return;
        var info = _infos[p.Stream];
        long off = FF.Rescale(_offsetHns, FF.HnsTimeBase, info.TimeBase);
        long pts = p.Pts - off, dts = p.Dts - off;
        if (pts < 0 && dts < 0) return;
        if (dts <= _lastDts[p.Stream]) dts = _lastDts[p.Stream] + 1;   // DTS strictement croissants (exigé par le muxeur)
        if (pts < dts) pts = dts;
        _lastDts[p.Stream] = dts;

        fixed (byte* src = data)
        {
            FF.Check(ffmpeg.av_new_packet(_pkt, data.Length), "Allocation paquet");
            System.Buffer.MemoryCopy(src, _pkt->data, data.Length, data.Length);
        }
        _pkt->pts = pts; _pkt->dts = dts; _pkt->duration = p.Duration;
        _pkt->stream_index = p.Stream;
        _pkt->flags = p.IsKey ? ffmpeg.AV_PKT_FLAG_KEY : 0;
        ffmpeg.av_packet_rescale_ts(_pkt, info.TimeBase, _streams[p.Stream]->time_base);
        int r = ffmpeg.av_interleaved_write_frame(_fmt, _pkt);
        if (r < 0)
        {
            if (r == ffmpeg.AVERROR(28)) // ENOSPC
                throw new UserFacingException("Le disque est plein : l'écriture du fichier a été arrêtée proprement. Libérez de l'espace disque.", FF.ErrorText(r));
            Log.Warn($"Paquet ignoré ({FF.ErrorText(r)})");
        }
    }

    /// <summary>Écrit tout un instantané du buffer, entrelacé par ordre chronologique.</summary>
    public static void WriteSnapshot(string path, ClipSnapshot snap, IReadOnlyDictionary<string, string>? metadata = null)
    {
        using var w = new MediaWriter(path, snap.Streams, snap.StartHns, live: false, metadata);
        var idx = new int[snap.Packets.Length];
        var pool = ArrayPool<byte>.Shared;
        while (true)
        {
            // Fusion des flux par instant de décodage (DTS converti en 100 ns)
            int best = -1; long bestT = long.MaxValue;
            for (int s = 0; s < snap.Packets.Length; s++)
            {
                if (idx[s] >= snap.Packets[s].Count) continue;
                var p = snap.Packets[s][idx[s]];
                long t = FF.Rescale(p.Dts, snap.Streams[s].TimeBase, FF.HnsTimeBase);
                if (t < bestT) { bestT = t; best = s; }
            }
            if (best < 0) break;
            var pk = snap.Packets[best][idx[best]++];
            var buf = pool.Rent(pk.Data!.Length);
            try
            {
                snap.Read(pk, buf);
                w.Write(pk, buf.AsSpan(0, pk.Data.Length));
            }
            finally { pool.Return(buf); }
        }
        w.Close();
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        if (_headerWritten)
        {
            ffmpeg.av_interleaved_write_frame(_fmt, null);
            int r = ffmpeg.av_write_trailer(_fmt);
            if (r < 0) Log.Warn($"Fin de fichier : {FF.ErrorText(r)}");
        }
        if (_fmt != null && _fmt->pb != null) ffmpeg.avio_closep(&_fmt->pb);
    }

    public void Dispose()
    {
        try { Close(); } catch (Exception ex) { Log.Warn("Fermeture du fichier", ex); }
        if (_pkt != null) { var p = _pkt; ffmpeg.av_packet_free(&p); _pkt = null; }
        if (_fmt != null) { ffmpeg.avformat_free_context(_fmt); _fmt = null; }
    }
}
