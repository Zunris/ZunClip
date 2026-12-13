using ZunClip.Core.Config;
using ZunClip.Core.Encoders;
using ZunClip.Core.Games;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;
using ZunClip.Core.Video;

namespace ZunClip.Core.Recording;

/// <summary>Source audio capable de produire des pistes encodées (implémentée par le moteur audio).</summary>
public interface IAudioCapture : IDisposable
{
    /// <summary>Pistes produites, dans l'ordre (le mix d'abord s'il est activé).</summary>
    IReadOnlyList<StreamInfo> Streams { get; }
    /// <summary>Démarre la capture : les paquets sont horodatés par rapport à <paramref name="t0Hns"/>.</summary>
    void Start(long t0Hns, int firstStreamIndex, PacketHandler sink);
    IReadOnlyList<string> Warnings { get; }
}

/// <summary>Réglages effectifs d'une session (config générale + profil du jeu éventuel).</summary>
public sealed class SessionPlan
{
    public required CaptureMode Mode { get; init; }
    public required DisplayInfo Display { get; init; }
    public IntPtr Window { get; init; }
    public Native.RECT? Crop { get; init; }
    public required VideoConfig Video { get; init; }
    public required bool LowEnd { get; init; }
    public required CaptureConfig Capture { get; init; }
    public GameInfo? Game { get; init; }
    public string? ProfileName { get; init; }
}

/// <summary>
/// Une session de capture : carte graphique, source d'images, conversion, encodeur vidéo,
/// capture audio, et le thread de cadence qui produit exactement N images par seconde.
/// </summary>
public sealed class CaptureSession : IDisposable
{
    public GraphicsDevice Gpu { get; private set; } = null!;
    public FrameSource Source { get; private set; } = null!;
    public FrameConverter Converter { get; private set; } = null!;
    public VideoEncoder VideoEncoder { get; private set; } = null!;
    public IAudioCapture? Audio { get; private set; }
    public List<StreamInfo> Streams { get; } = new();
    public long T0 { get; private set; }
    public SessionPlan Plan { get; }
    public List<string> Warnings { get; } = new();

    private readonly PacketHandler _sink;
    private readonly PrivacyMasker _masker;
    private readonly Func<PrivacyConfig> _privacy;
    private Thread? _videoThread;
    private volatile bool _stop;
    private volatile bool _forceKey;

    // Statistiques
    public long FramesEncoded { get; private set; }
    public long FramesDuplicated { get; private set; }
    public long FramesSkipped { get; private set; }
    public double AvgFrameMs { get; private set; }
    public Exception? Failure { get; private set; }
    public event Action<Exception>? Failed;

    public CaptureSession(SessionPlan plan, PacketHandler sink, Func<PrivacyConfig> privacy)
    {
        Plan = plan;
        _sink = sink;
        _privacy = privacy;
        _masker = new PrivacyMasker(privacy);
    }

    public void Start(Func<IAudioCapture?> audioFactory)
    {
        var cap = Plan.Capture;
        // Capture d'une fenêtre (jeu) : seul Windows Graphics Capture en est capable. Jamais de repli sur l'écran entier.
        if (Plan.Window != IntPtr.Zero && !WgcFrameSource.IsSupported)
            throw new UserFacingException("Cette version de Windows ne permet pas de filmer uniquement la fenêtre du jeu. Passez en capture de l'écran (Paramètres, Capture).");
        bool useDxgi = Plan.Window == IntPtr.Zero && (cap.Method == CaptureMethod.Dxgi || (cap.Method == CaptureMethod.Auto && !WgcFrameSource.IsSupported));
        // DXGI exige le périphérique sur la carte qui affiche l'écran ; WGC sait copier entre cartes.
        Gpu = GraphicsDevice.Create(useDxgi ? Plan.Display.AdapterName : cap.Adapter, useDxgi ? Plan.Display.AdapterIndex : -1);

        int fps = Plan.LowEnd ? Math.Min(30, Plan.Video.Fps) : Plan.Video.Fps;
        Source = CreateSource(useDxgi, fps);

        // Taille du contenu : celle de l'écran, ou de la fenêtre (on attend la 1re image).
        (int srcW, int srcH) = (Plan.Display.Width, Plan.Display.Height);
        if (Plan.Window != IntPtr.Zero)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (Source.ContentSize.W == 0 && sw.ElapsedMilliseconds < 1500) Thread.Sleep(10);
            if (Source.ContentSize.W > 0) (srcW, srcH) = Source.ContentSize;
            else { var r = Native.GetVisibleBounds(Plan.Window); (srcW, srcH) = (Math.Max(r.Width, 320), Math.Max(r.Height, 240)); }
        }
        if (Plan.Crop is { } c) (srcW, srcH) = (c.Width, c.Height);

        var codec = Plan.Video.Codec;
        var (outW, outH) = ComputeOutputSize(Plan.Video, srcW, srcH, Plan.LowEnd);
        var (enc, warn) = EncoderCatalog.Choose(Gpu, Plan.Video.Encoder, codec);
        if (warn != null) Warnings.Add(warn);
        if (enc.Codec == VideoCodec.H264 && outW > 4096)
        {
            // Limite matérielle H.264 : 4096 px de large (écrans 32:9). On réduit en gardant les proportions.
            outH = (int)(outH * 4096.0 / outW) & ~1; outW = 4096;
            Warnings.Add("Image trop large pour le H.264 : la largeur est réduite à 4096 px. Choisissez HEVC ou AV1 pour garder la pleine définition.");
        }
        Converter = new FrameConverter(Gpu, outW, outH);
        var p = BuildParams(Plan.Video, outW, outH, fps, enc.Codec, Plan.LowEnd);
        VideoEncoder = new VideoEncoder(Gpu, enc, p) { StreamIndex = 0 };
        Streams.Add(VideoEncoder.StreamInfo);

        Audio = audioFactory();
        if (Audio != null)
        {
            Streams.AddRange(Audio.Streams);
            Warnings.AddRange(Audio.Warnings);
        }

        T0 = HnsClock.Now;
        Audio?.Start(T0, 1, _sink);
        _videoThread = new Thread(VideoLoop) { IsBackground = true, Name = "Cadence vidéo", Priority = ThreadPriority.AboveNormal };
        _videoThread.Start();
        Log.Info($"Session démarrée : {Source.Description} → {outW}×{outH} @ {fps} FPS avec {enc.Name}, {Streams.Count - 1} piste(s) audio");
    }

    private FrameSource CreateSource(bool useDxgi, int fps)
    {
        var cap = Plan.Capture;
        bool hdr = Plan.Display.IsHdr;
        if (!useDxgi)
        {
            try
            {
                FrameSource s = Plan.Window != IntPtr.Zero
                    ? WgcFrameSource.ForWindow(Gpu, Plan.Window, cap.CaptureCursor, hdr, fps)
                    : WgcFrameSource.ForMonitor(Gpu, Plan.Display, cap.CaptureCursor, fps);
                s.Start();
                return s;
            }
            catch (Exception ex) when (Plan.Window == IntPtr.Zero && cap.Method == CaptureMethod.Auto)
            {
                Log.Warn("WGC indisponible, repli sur DXGI Desktop Duplication", ex);
                Warnings.Add("La capture Windows Graphics Capture a échoué : la capture DXGI est utilisée (curseur non affiché).");
            }
        }
        var d = new DxgiFrameSource(Gpu, Plan.Display);
        d.Start();
        return d;
    }

    /// <summary>
    /// Résolution de sortie : on garde les proportions de la source (21:9, 32:9…), sans jamais agrandir l'image.
    /// « 1080 » = 1080 lignes ; « custom » = taille exacte avec bandes noires si besoin.
    /// </summary>
    public static (int W, int H) ComputeOutputSize(VideoConfig v, int srcW, int srcH, bool lowEnd)
    {
        int w, h;
        if (v.Resolution == "custom") { w = v.CustomWidth; h = v.CustomHeight; }
        else
        {
            int target = v.Resolution switch { "2160" => 2160, "1440" => 1440, "1080" => 1080, "900" => 900, "720" => 720, _ => srcH };
            if (lowEnd) target = Math.Min(target, 720);
            target = Math.Min(target, srcH);
            h = target;
            w = (int)Math.Round(srcW * (target / (double)srcH));
        }
        return (Math.Max(128, w & ~1), Math.Max(128, h & ~1));
    }

    public static VideoEncodeParams BuildParams(VideoConfig v, int w, int h, int fps, VideoCodec codec, bool lowEnd)
    {
        // Préréglages simples → débit et qualité, proportionnels au nombre de pixels par seconde.
        double pixelRate = w * (double)h * fps / (1920.0 * 1080 * 60);
        int bitrate = v.Preset switch
        {
            QualityPreset.Light => (int)(8000 * pixelRate),
            QualityPreset.Balanced => (int)(16000 * pixelRate),
            QualityPreset.Max => (int)(40000 * pixelRate),
            QualityPreset.Lossless => (int)(200000 * pixelRate),
            _ => v.BitrateKbps,
        };
        if (codec != VideoCodec.H264 && v.Preset != QualityPreset.Custom) bitrate = bitrate * 7 / 10;   // HEVC/AV1 : ~30 % plus efficaces
        bitrate = Math.Clamp(bitrate, 2000, 400000);
        var rc = v.Preset == QualityPreset.Custom ? v.RateControl : v.Preset == QualityPreset.Lossless ? RateControl.Cqp : RateControl.Vbr;
        int quality = v.Preset switch { QualityPreset.Light => 28, QualityPreset.Balanced => 24, QualityPreset.Max => 18, QualityPreset.Lossless => 0, _ => v.Quality };
        return new VideoEncodeParams(w, h, fps, codec, rc, bitrate, quality, v.Preset, v.GopSeconds, lowEnd);
    }

    /// <summary>Demande une image clé immédiate (début d'enregistrement).</summary>
    public void RequestKeyframe() => _forceKey = true;

    private void VideoLoop()
    {
        var mm = Native.EnterMmcss("Capture");
        using var timer = new Native.PreciseTimer();
        int fps = VideoEncoder.Params.Fps;
        long nextIndex = 0;
        long lastFrameId = -1;
        bool haveFrame = false;
        double emaMs = 0;
        bool monitorCapture = Plan.Window == IntPtr.Zero;
        try
        {
            while (!_stop)
            {
                long now = HnsClock.Now - T0;
                long target = now * fps / HnsClock.PerSecond;
                if (target < nextIndex)
                {
                    long due = nextIndex * HnsClock.PerSecond / fps;
                    timer.Wait(due - now);
                    continue;
                }
                if (target - nextIndex > fps)
                {
                    // Plus d'une seconde de retard (PC surchargé, veille…) : on saute plutôt que de rattraper.
                    FramesSkipped += target - nextIndex;
                    nextIndex = target;
                }
                if (Source.IsLost || Gpu.IsLost)
                    throw new UserFacingException(Gpu.IsLost
                        ? "La carte graphique a été réinitialisée (mise à jour du pilote ou plantage du GPU). La capture redémarre…"
                        : $"La source de capture n'est plus disponible : {Source.LostReason}.");

                var t = System.Diagnostics.Stopwatch.GetTimestamp();
                bool converted = false;
                var masks = monitorCapture && _privacy().HiddenWindows.Count > 0
                    ? _masker.GetMasks(Plan.Display.Bounds) : (IReadOnlyList<Native.RECT>)Array.Empty<Native.RECT>();
                Source.UseLatest((tex, w, h, id) =>
                {
                    if (id == lastFrameId && masks.Count == 0) return;   // image inchangée : on réencode la précédente
                    Converter.Convert(tex, w, h, Source.IsHdr, Plan.Display.SdrWhiteNits, Plan.Display.MaxLuminanceNits, Plan.Crop, masks, _privacy().Style);
                    lastFrameId = id;
                    converted = true;
                });
                if (converted) haveFrame = true; else if (haveFrame) FramesDuplicated++;
                if (!haveFrame) { nextIndex = target + 1; continue; }

                if (_forceKey) { _forceKey = false; VideoEncoder.ForceKeyframeNext = true; }
                VideoEncoder.Encode(Converter.Output, nextIndex, _sink);
                nextIndex++;
                FramesEncoded++;
                double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                emaMs = emaMs == 0 ? ms : emaMs * 0.98 + ms * 0.02;
                AvgFrameMs = emaMs;
            }
        }
        catch (Exception ex)
        {
            if (!_stop)
            {
                Failure = ex;
                Log.Error("Arrêt du thread vidéo", ex);
                try { Failed?.Invoke(ex); } catch { }
            }
        }
        finally
        {
            if (mm != IntPtr.Zero) Native.AvRevertMmThreadCharacteristics(mm);
        }
    }

    public void Dispose()
    {
        _stop = true;
        _videoThread?.Join(3000);
        try { Audio?.Dispose(); } catch (Exception ex) { Log.Warn("Arrêt audio", ex); }
        try { VideoEncoder?.Flush(_sink); } catch { }
        VideoEncoder?.Dispose();
        Converter?.Dispose();
        Source?.Dispose();
        Gpu?.Dispose();
    }
}
