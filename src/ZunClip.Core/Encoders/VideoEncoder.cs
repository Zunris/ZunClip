using ZunClip.Core.Config;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;
using ZunClip.Core.Video;
using FFmpeg.AutoGen;
using Vortice.Direct3D11;
using Vortice.DXGI;
using ID3D11Texture2D = Vortice.Direct3D11.ID3D11Texture2D;

namespace ZunClip.Core.Encoders;

/// <summary>Paramètres effectifs d'encodage vidéo (après application des préréglages et du profil de jeu).</summary>
public sealed record VideoEncodeParams(
    int Width, int Height, int Fps, VideoCodec Codec, RateControl RateControl,
    int BitrateKbps, int Quality, QualityPreset Preset, int GopSeconds, bool LowEnd);

/// <summary>Paquet compressé produit par un encodeur (vidéo ou audio).</summary>
public sealed class EncodedPacket
{
    public int Stream;
    public long Pts, Dts, Duration;   // dans la base de temps du flux
    public bool IsKey;
    public long TimeHns;              // instant de présentation, relatif au début de session (100 ns)
    public Buffer.PacketData? Data;   // octets compressés (en RAM ou sur disque)
}

/// <summary>Reçoit un paquet tout juste encodé : <paramref name="data"/> n'est valide que pendant l'appel.</summary>
public delegate void PacketHandler(EncodedPacket packet, ReadOnlySpan<byte> data);

/// <summary>
/// Encodeur vidéo FFmpeg. Avec NVENC/AMF/QSV, les images sont transmises sous forme de textures D3D11
/// (aucune copie vers la RAM). Avec un encodeur logiciel, l'image est relue depuis le GPU.
/// </summary>
public sealed unsafe class VideoEncoder : IDisposable
{
    private AVCodecContext* _ctx;
    private AVBufferRef* _hwDevice;
    private AVBufferRef* _hwFrames;
    private AVFrame* _swFrame;
    private AVPacket* _pkt;
    private readonly GraphicsDevice _gpu;
    private ID3D11Texture2D? _staging;
    public EncoderInfo Encoder { get; }
    public VideoEncodeParams Params { get; }
    public StreamInfo StreamInfo { get; }
    public bool UsesGpuFrames { get; }
    public int StreamIndex { get; set; }
    /// <summary>La prochaine image sera une image clé (IDR) : utilisé au début d'un enregistrement.</summary>
    public bool ForceKeyframeNext { get; set; }

    public VideoEncoder(GraphicsDevice gpu, EncoderInfo encoder, VideoEncodeParams p)
    {
        FF.EnsureLoaded();
        _gpu = gpu;
        Encoder = encoder;
        Params = p;
        UsesGpuFrames = encoder.GpuFrames;
        var codec = ffmpeg.avcodec_find_encoder_by_name(encoder.Name);
        if (codec == null) throw new UserFacingException($"L'encodeur {encoder.Label} n'est pas disponible dans cette version de FFmpeg.");
        _ctx = ffmpeg.avcodec_alloc_context3(codec);
        try
        {
            Configure(codec, p);
            AVDictionary* opts = null;
            ApplyOptions(&opts, p);
            int r = ffmpeg.avcodec_open2(_ctx, codec, &opts);
            ffmpeg.av_dict_free(&opts);
            if (r < 0)
                throw new UserFacingException(
                    $"Impossible de démarrer l'encodeur {encoder.Label} ({p.Width}×{p.Height} à {p.Fps} FPS). " +
                    "Essayez une résolution ou un nombre d'images par seconde plus bas, ou un autre encodeur dans les paramètres vidéo.",
                    FF.ErrorText(r));
        }
        catch
        {
            Dispose();
            throw;
        }
        _pkt = ffmpeg.av_packet_alloc();
        StreamInfo = new StreamInfo(_ctx, "Vidéo", true);
        Log.Info($"Encodeur vidéo {encoder.Name} : {p.Width}×{p.Height} {p.Fps} FPS, {p.RateControl} {p.BitrateKbps} kb/s, préréglage {p.Preset}");
    }

    private void Configure(AVCodec* codec, VideoEncodeParams p)
    {
        _ctx->width = p.Width;
        _ctx->height = p.Height;
        _ctx->time_base = new AVRational { num = 1, den = p.Fps };
        _ctx->framerate = new AVRational { num = p.Fps, den = 1 };
        _ctx->gop_size = Math.Max(1, p.Fps * p.GopSeconds);
        _ctx->max_b_frames = 0;           // pas d'images B : découpe du buffer exacte et latence minimale
        _ctx->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;   // en-têtes séparés (requis pour MKV/MP4)
        _ctx->color_range = AVColorRange.AVCOL_RANGE_MPEG;
        _ctx->colorspace = AVColorSpace.AVCOL_SPC_BT709;
        _ctx->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
        _ctx->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;
        _ctx->thread_count = Encoder.IsHardware ? 1 : Math.Clamp(Environment.ProcessorCount / 2, 2, 8);

        long bitrate = (long)p.BitrateKbps * 1000;
        bool svtQuality = Encoder.Name == "libsvtav1" && p.RateControl != RateControl.Cbr;
        if ((p.RateControl != RateControl.Cqp || p.Preset == QualityPreset.Lossless) && !svtQuality)
        {
            _ctx->bit_rate = bitrate;
            _ctx->rc_max_rate = p.RateControl == RateControl.Cbr ? bitrate : bitrate * 3 / 2;
            _ctx->rc_buffer_size = (int)Math.Min(int.MaxValue, bitrate * 2);
        }

        if (UsesGpuFrames)
        {
            // Contexte matériel D3D11 partagé avec la capture : l'encodeur lit directement les textures.
            _hwDevice = ffmpeg.av_hwdevice_ctx_alloc(AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA);
            var devCtx = (AVHWDeviceContext*)_hwDevice->data;
            var d3d = (AVD3D11VADeviceContext*)devCtx->hwctx;
            _gpu.Device.AddRef();   // FFmpeg relâchera cette référence à la libération
            d3d->device = (FFmpeg.AutoGen.ID3D11Device*)_gpu.Device.NativePointer;
            FF.Check(ffmpeg.av_hwdevice_ctx_init(_hwDevice), "av_hwdevice_ctx_init");

            // Pool de textures NV12 pour l'encodeur. Les contraintes varient selon les pilotes :
            // on essaie plusieurs combinaisons de « bind flags » jusqu'à ce que la création réussisse.
            int r = -1;
            // initial_pool_size = 0 : textures individuelles (les tableaux de textures NV12 « render target »
            // sont refusés par certains pilotes). NVENC/AMF enregistrent ces textures au fil de l'eau.
            foreach (uint bind in new uint[] { (uint)BindFlags.RenderTarget, 0u })
            {
                _hwFrames = ffmpeg.av_hwframe_ctx_alloc(_hwDevice);
                var fc = (AVHWFramesContext*)_hwFrames->data;
                fc->format = AVPixelFormat.AV_PIX_FMT_D3D11;
                fc->sw_format = AVPixelFormat.AV_PIX_FMT_NV12;
                fc->width = p.Width;
                fc->height = p.Height;
                fc->initial_pool_size = 0;
                ((AVD3D11VAFramesContext*)fc->hwctx)->BindFlags = bind;
                r = ffmpeg.av_hwframe_ctx_init(_hwFrames);
                if (r >= 0) { Log.Debug($"Pool D3D11 créé (bind=0x{bind:X})"); break; }
                var b = _hwFrames; ffmpeg.av_buffer_unref(&b); _hwFrames = null;
            }
            FF.Check(r, "av_hwframe_ctx_init");
            _ctx->hw_frames_ctx = ffmpeg.av_buffer_ref(_hwFrames);
            _ctx->hw_device_ctx = ffmpeg.av_buffer_ref(_hwDevice);
            _ctx->pix_fmt = AVPixelFormat.AV_PIX_FMT_D3D11;
            _ctx->sw_pix_fmt = AVPixelFormat.AV_PIX_FMT_NV12;
        }
        else
        {
            _ctx->pix_fmt = Encoder.Name == "libsvtav1" || Encoder.Name == "libopenh264" ? AVPixelFormat.AV_PIX_FMT_YUV420P : AVPixelFormat.AV_PIX_FMT_NV12;
        }
    }

    /// <summary>Options propres à chaque famille d'encodeur, traduites depuis nos préréglages simples.</summary>
    private void ApplyOptions(AVDictionary** o, VideoEncodeParams p)
    {
        void Set(string k, string v) => ffmpeg.av_dict_set(o, k, v, 0);
        string n = Encoder.Name;
        int q = p.Quality;
        if (n.EndsWith("_nvenc"))
        {
            Set("preset", p.LowEnd ? "p1" : p.Preset switch { QualityPreset.Light => "p2", QualityPreset.Max => "p6", QualityPreset.Lossless => "p7", _ => "p4" });
            Set("tune", p.Preset == QualityPreset.Lossless ? "lossless" : "hq");
            Set("rc", p.Preset == QualityPreset.Lossless ? "constqp" : p.RateControl switch { RateControl.Cbr => "cbr", RateControl.Cqp => "constqp", _ => "vbr" });
            if (p.RateControl == RateControl.Vbr) Set("cq", q.ToString());
            if (p.RateControl == RateControl.Cqp && p.Preset != QualityPreset.Lossless) Set("qp", q.ToString());
            Set("delay", "0");
            Set("rc-lookahead", "0");
            Set("spatial-aq", p.LowEnd ? "0" : "1");
            Set("forced-idr", "1");
            Set("strict_gop", "1");
            Set("multipass", p.Preset == QualityPreset.Max ? "qres" : "disabled");
            if (p.Codec == VideoCodec.H264) Set("profile", "high");
        }
        else if (n.EndsWith("_amf"))
        {
            Set("usage", "lowlatency_high_quality");
            Set("quality", p.LowEnd ? "speed" : p.Preset switch { QualityPreset.Light => "speed", QualityPreset.Max or QualityPreset.Lossless => "quality", _ => "balanced" });
            Set("rc", p.RateControl switch { RateControl.Cbr => "cbr", RateControl.Cqp => "cqp", _ => "vbr_peak" });
            if (p.RateControl == RateControl.Cqp) { Set("qp_i", q.ToString()); Set("qp_p", q.ToString()); }
            Set("forced_idr", "1");
        }
        else if (n.EndsWith("_qsv"))
        {
            Set("preset", p.LowEnd ? "veryfast" : p.Preset switch { QualityPreset.Light => "faster", QualityPreset.Max => "slow", _ => "medium" });
            if (p.RateControl == RateControl.Cqp) Set("global_quality", q.ToString());
            Set("async_depth", "1");
        }
        else if (n.EndsWith("_mf"))
        {
            Set("rate_control", p.RateControl switch { RateControl.Cbr => "cbr", RateControl.Cqp => "quality", _ => "pc_vbr" });
            Set("scenario", "display_remoting");
            Set("hw_encoding", Encoder.IsHardware ? "1" : "0");
            if (p.RateControl == RateControl.Cqp) Set("quality", Math.Clamp(100 - q * 2, 1, 100).ToString());
        }
        else if (n == "libopenh264")
        {
            Set("rc_mode", "bitrate");
            Set("allow_skip_frames", "0");
        }
        else if (n == "libsvtav1")
        {
            Set("preset", p.LowEnd ? "12" : p.Preset switch { QualityPreset.Light => "11", QualityPreset.Max => "8", _ => "10" });
            if (p.RateControl != RateControl.Cbr) Set("crf", Math.Clamp(q + 8, 1, 63).ToString());
            Set("svtav1-params", "tune=0:fast-decode=1");
        }
    }

    /// <summary>
    /// Encode l'image NV12 contenue dans <paramref name="nv12"/> avec l'horodatage <paramref name="pts"/> (n° d'image).
    /// Les paquets produits sont passés à <paramref name="onPacket"/>.
    /// </summary>
    public void Encode(ID3D11Texture2D nv12, long pts, PacketHandler onPacket)
    {
        AVFrame* frame = ffmpeg.av_frame_alloc();
        try
        {
            if (UsesGpuFrames)
            {
                FF.Check(ffmpeg.av_hwframe_get_buffer(_hwFrames, frame, 0), "av_hwframe_get_buffer");
                // data[0] = texture tableau du pool FFmpeg, data[1] = indice de la tranche
                var target = new ID3D11Texture2D((IntPtr)frame->data[0]);
                target.AddRef();
                using (target)
                {
                    _gpu.Context.CopySubresourceRegion(target, (uint)(long)frame->data[1], 0, 0, 0, nv12, 0, null);
                }
            }
            else
            {
                ReadBackToFrame(nv12, frame);
            }
            frame->pts = pts;
            if (ForceKeyframeNext)
            {
                frame->pict_type = AVPictureType.AV_PICTURE_TYPE_I;
                ForceKeyframeNext = false;
            }
            int r = ffmpeg.avcodec_send_frame(_ctx, frame);
            if (r < 0 && r != ffmpeg.AVERROR(ffmpeg.EAGAIN)) throw new InvalidOperationException($"Encodage vidéo : {FF.ErrorText(r)}");
            Drain(onPacket);
        }
        finally
        {
            ffmpeg.av_frame_free(&frame);
        }
    }

    /// <summary>Encodeur logiciel : copie GPU → RAM de l'image NV12 puis conversion éventuelle en YUV420P.</summary>
    private void ReadBackToFrame(ID3D11Texture2D nv12, AVFrame* frame)
    {
        int w = Params.Width, h = Params.Height;
        _staging ??= _gpu.Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = Format.NV12,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read,
        });
        _gpu.Context.CopyResource(_staging, nv12);
        frame->format = (int)_ctx->pix_fmt;
        frame->width = w; frame->height = h;
        FF.Check(ffmpeg.av_frame_get_buffer(frame, 32), "av_frame_get_buffer");
        var map = _gpu.Context.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            byte* src = (byte*)map.DataPointer;
            int pitch = (int)map.RowPitch;
            // Plan Y
            for (int y = 0; y < h; y++)
                System.Buffer.MemoryCopy(src + y * pitch, frame->data[0] + y * frame->linesize[0], frame->linesize[0], w);
            byte* uv = src + pitch * h;
            if (_ctx->pix_fmt == AVPixelFormat.AV_PIX_FMT_NV12)
            {
                for (int y = 0; y < h / 2; y++)
                    System.Buffer.MemoryCopy(uv + y * pitch, frame->data[1] + y * frame->linesize[1], frame->linesize[1], w);
            }
            else
            {
                // NV12 → YUV420P : désentrelacement U/V
                for (int y = 0; y < h / 2; y++)
                {
                    byte* line = uv + y * pitch;
                    byte* du = frame->data[1] + y * frame->linesize[1];
                    byte* dv = frame->data[2] + y * frame->linesize[2];
                    for (int x = 0; x < w / 2; x++) { du[x] = line[2 * x]; dv[x] = line[2 * x + 1]; }
                }
            }
        }
        finally { _gpu.Context.Unmap(_staging, 0); }
    }

    private void Drain(PacketHandler onPacket)
    {
        while (true)
        {
            int r = ffmpeg.avcodec_receive_packet(_ctx, _pkt);
            if (r == ffmpeg.AVERROR(ffmpeg.EAGAIN) || r == ffmpeg.AVERROR_EOF) return;
            if (r < 0) throw new InvalidOperationException($"Encodage vidéo : {FF.ErrorText(r)}");
            try
            {
                long pts = _pkt->pts, dts = _pkt->dts == ffmpeg.AV_NOPTS_VALUE ? pts : _pkt->dts;
                onPacket(new EncodedPacket
                {
                    Stream = StreamIndex,
                    Pts = pts, Dts = dts, Duration = Math.Max(1, _pkt->duration),
                    IsKey = (_pkt->flags & ffmpeg.AV_PKT_FLAG_KEY) != 0,
                    TimeHns = pts * HnsClock.PerSecond / Params.Fps,
                }, new ReadOnlySpan<byte>(_pkt->data, _pkt->size));
            }
            finally { ffmpeg.av_packet_unref(_pkt); }
        }
    }

    public void Flush(PacketHandler onPacket)
    {
        if (_ctx == null) return;
        ffmpeg.avcodec_send_frame(_ctx, null);
        try { Drain(onPacket); } catch (Exception ex) { Log.Warn("Vidage de l'encodeur vidéo", ex); }
    }

    public void Dispose()
    {
        if (_pkt != null) { var p = _pkt; ffmpeg.av_packet_free(&p); _pkt = null; }
        if (_swFrame != null) { var f = _swFrame; ffmpeg.av_frame_free(&f); _swFrame = null; }
        if (_ctx != null) { var c = _ctx; ffmpeg.avcodec_free_context(&c); _ctx = null; }
        if (_hwFrames != null) { var b = _hwFrames; ffmpeg.av_buffer_unref(&b); _hwFrames = null; }
        if (_hwDevice != null) { var b = _hwDevice; ffmpeg.av_buffer_unref(&b); _hwDevice = null; }
        _staging?.Dispose(); _staging = null;
    }
}
