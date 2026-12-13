using ZunClip.Core.Config;
using ZunClip.Core.Encoders;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;
using FFmpeg.AutoGen;

namespace ZunClip.Core.Audio;

/// <summary>
/// Encodeur d'une piste audio (AAC, Opus ou FLAC), 48 kHz stéréo.
/// Reçoit des blocs de 10 ms du mixeur et produit des paquets horodatés en échantillons depuis le début de session.
/// </summary>
public sealed unsafe class AudioTrackEncoder : IDisposable
{
    private AVCodecContext* _ctx;
    private AVFrame* _frame;
    private AVPacket* _pkt;
    private readonly float[] _fifo;
    private int _fifoCount;
    private long _fifoPos = long.MinValue;   // position (échantillons) du premier échantillon de la file
    private readonly int _frameSize;
    public StreamInfo StreamInfo { get; }
    public int StreamIndex { get; set; }
    public string Title { get; }

    public AudioTrackEncoder(AudioCodec codec, int bitrateKbps, string title, bool isDefault)
    {
        FF.EnsureLoaded();
        Title = title;
        string name = codec switch { AudioCodec.Opus => "libopus", AudioCodec.Flac => "flac", _ => "aac" };
        var c = ffmpeg.avcodec_find_encoder_by_name(name);
        if (c == null) throw new UserFacingException($"L'encodeur audio {name} est introuvable.");
        _ctx = ffmpeg.avcodec_alloc_context3(c);
        _ctx->sample_rate = 48000;
        AVChannelLayout stereo;
        ffmpeg.av_channel_layout_default(&stereo, 2);
        _ctx->ch_layout = stereo;
        _ctx->sample_fmt = codec switch { AudioCodec.Aac => AVSampleFormat.AV_SAMPLE_FMT_FLTP, AudioCodec.Opus => AVSampleFormat.AV_SAMPLE_FMT_FLT, _ => AVSampleFormat.AV_SAMPLE_FMT_S16 };
        _ctx->time_base = new AVRational { num = 1, den = 48000 };
        _ctx->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
        if (codec != AudioCodec.Flac) _ctx->bit_rate = Math.Clamp(bitrateKbps, 64, 510) * 1000L;
        AVDictionary* opts = null;
        if (codec == AudioCodec.Opus) { ffmpeg.av_dict_set(&opts, "application", "audio", 0); ffmpeg.av_dict_set(&opts, "frame_duration", "20", 0); }
        if (codec == AudioCodec.Aac) ffmpeg.av_dict_set(&opts, "aac_coder", "fast", 0);
        int r = ffmpeg.avcodec_open2(_ctx, c, &opts);
        ffmpeg.av_dict_free(&opts);
        if (r < 0) throw new UserFacingException($"Impossible de démarrer l'encodeur audio {name}.", FF.ErrorText(r));
        _frameSize = _ctx->frame_size > 0 ? _ctx->frame_size : 1024;
        _fifo = new float[_frameSize * 2 * 4];
        _frame = ffmpeg.av_frame_alloc();
        _pkt = ffmpeg.av_packet_alloc();
        StreamInfo = new StreamInfo(_ctx, title, isDefault);
    }

    /// <summary>Ajoute un bloc stéréo entrelacé commençant à la position <paramref name="pos"/> (échantillons).</summary>
    public void Push(long pos, ReadOnlySpan<float> stereo, PacketHandler sink)
    {
        int frames = stereo.Length / 2;
        if (_fifoPos == long.MinValue) _fifoPos = pos;
        int offset = 0;
        while (offset < frames)
        {
            int take = Math.Min(frames - offset, _frameSize - _fifoCount);
            stereo.Slice(offset * 2, take * 2).CopyTo(_fifo.AsSpan(_fifoCount * 2));
            _fifoCount += take;
            offset += take;
            if (_fifoCount == _frameSize)
            {
                EncodeFrame(_fifoPos, sink);
                _fifoPos += _frameSize;
                _fifoCount = 0;
            }
        }
    }

    private void EncodeFrame(long pts, PacketHandler sink)
    {
        _frame->nb_samples = _frameSize;
        _frame->format = (int)_ctx->sample_fmt;
        _frame->sample_rate = 48000;
        _frame->ch_layout = _ctx->ch_layout;
        FF.Check(ffmpeg.av_frame_get_buffer(_frame, 0), "av_frame_get_buffer (audio)");
        switch (_ctx->sample_fmt)
        {
            case AVSampleFormat.AV_SAMPLE_FMT_FLTP:
                var l = new Span<float>(_frame->data[0], _frameSize);
                var r = new Span<float>(_frame->data[1], _frameSize);
                for (int i = 0; i < _frameSize; i++) { l[i] = _fifo[2 * i]; r[i] = _fifo[2 * i + 1]; }
                break;
            case AVSampleFormat.AV_SAMPLE_FMT_FLT:
                _fifo.AsSpan(0, _frameSize * 2).CopyTo(new Span<float>(_frame->data[0], _frameSize * 2));
                break;
            default:
                var s = new Span<short>(_frame->data[0], _frameSize * 2);
                for (int i = 0; i < _frameSize * 2; i++) s[i] = (short)Math.Clamp(_fifo[i] * 32767f, -32768f, 32767f);
                break;
        }
        _frame->pts = pts;
        int ret = ffmpeg.avcodec_send_frame(_ctx, _frame);
        ffmpeg.av_frame_unref(_frame);
        if (ret < 0) { Log.Warn($"Encodage audio « {Title} » : {FF.ErrorText(ret)}"); return; }
        Drain(sink);
    }

    private void Drain(PacketHandler sink)
    {
        while (ffmpeg.avcodec_receive_packet(_ctx, _pkt) >= 0)
        {
            try
            {
                long pts = _pkt->pts;
                sink(new EncodedPacket
                {
                    Stream = StreamIndex, Pts = pts, Dts = _pkt->dts == ffmpeg.AV_NOPTS_VALUE ? pts : _pkt->dts,
                    Duration = _pkt->duration > 0 ? _pkt->duration : _frameSize, IsKey = true,
                    TimeHns = pts * HnsClock.PerSecond / 48000,
                }, new ReadOnlySpan<byte>(_pkt->data, _pkt->size));
            }
            finally { ffmpeg.av_packet_unref(_pkt); }
        }
    }

    public void Flush(PacketHandler sink)
    {
        if (_ctx == null) return;
        ffmpeg.avcodec_send_frame(_ctx, null);
        Drain(sink);
    }

    public void Dispose()
    {
        if (_pkt != null) { var p = _pkt; ffmpeg.av_packet_free(&p); _pkt = null; }
        if (_frame != null) { var f = _frame; ffmpeg.av_frame_free(&f); _frame = null; }
        if (_ctx != null) { var c = _ctx; ffmpeg.avcodec_free_context(&c); _ctx = null; }
    }
}
