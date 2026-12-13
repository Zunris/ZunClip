using ZunClip.Core.Config;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;
using ZunClip.Core.Video;
using FFmpeg.AutoGen;
using Vortice.Direct3D11;
using Vortice.DXGI;
using ID3D11Texture2D = Vortice.Direct3D11.ID3D11Texture2D;

namespace ZunClip.Core.Encoders;

public sealed record EncoderInfo(string Name, VideoCodec Codec, string Vendor, bool IsHardware, bool GpuFrames, int Priority)
{
    public string Label => $"{Vendor} {Codec switch { VideoCodec.H264 => "H.264", VideoCodec.Hevc => "HEVC", _ => "AV1" }}{(IsHardware ? "" : " (processeur)")}";
}

/// <summary>
/// Détecte les encodeurs réellement utilisables sur ce PC en essayant d'en ouvrir un de chaque type
/// (une seule fois au démarrage, ~1 s). Ordre de préférence : NVENC &gt; AMF &gt; QuickSync &gt; Media Foundation &gt; CPU.
/// </summary>
public static class EncoderCatalog
{
    private static readonly EncoderInfo[] Candidates =
    {
        new("h264_nvenc", VideoCodec.H264, "NVIDIA NVENC", true, true, 100),
        new("hevc_nvenc", VideoCodec.Hevc, "NVIDIA NVENC", true, true, 100),
        new("av1_nvenc",  VideoCodec.Av1,  "NVIDIA NVENC", true, true, 100),
        new("h264_amf",   VideoCodec.H264, "AMD AMF", true, true, 90),
        new("hevc_amf",   VideoCodec.Hevc, "AMD AMF", true, true, 90),
        new("av1_amf",    VideoCodec.Av1,  "AMD AMF", true, true, 90),
        new("h264_qsv",   VideoCodec.H264, "Intel QuickSync", true, true, 80),
        new("hevc_qsv",   VideoCodec.Hevc, "Intel QuickSync", true, true, 80),
        new("av1_qsv",    VideoCodec.Av1,  "Intel QuickSync", true, true, 80),
        new("h264_mf",    VideoCodec.H264, "Media Foundation", true, false, 50),
        new("hevc_mf",    VideoCodec.Hevc, "Media Foundation", true, false, 50),
        new("libopenh264", VideoCodec.H264, "OpenH264", false, false, 10),
        new("libsvtav1",  VideoCodec.Av1,  "SVT-AV1", false, false, 9),
    };

    private static List<EncoderInfo>? _available;
    private static string _probedAdapter = "";

    public static IReadOnlyList<EncoderInfo> All => Candidates;

    /// <summary>Encodeurs testés avec succès sur la carte du périphérique fourni.</summary>
    public static IReadOnlyList<EncoderInfo> GetAvailable(GraphicsDevice gpu)
    {
        if (_available != null && _probedAdapter == gpu.Info.Name) return _available;
        FF.EnsureLoaded();
        var list = new List<EncoderInfo>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var nv12 = gpu.Device.CreateTexture2D(new Texture2DDescription
        {
            Width = 640, Height = 360, MipLevels = 1, ArraySize = 1, Format = Format.NV12,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget,
        });
        foreach (var c in Candidates)
        {
            // Inutile de tester un encodeur matériel d'un autre fabricant que la carte utilisée.
            if (c.GpuFrames && !c.Vendor.StartsWith(gpu.Info.Vendor, StringComparison.OrdinalIgnoreCase)
                && !(c.Vendor.StartsWith("Intel") && gpu.Info.Vendor == "Intel")) continue;
            if (c.Name.EndsWith("_mf") && list.Any(e => e.Codec == c.Codec && e.GpuFrames)) continue;
            unsafe { if (ffmpeg.avcodec_find_encoder_by_name(c.Name) == null) continue; }
            try
            {
                using var enc = new VideoEncoder(gpu, c, new VideoEncodeParams(640, 360, 30, c.Codec, RateControl.Vbr, 2000, 23, QualityPreset.Balanced, 1, false));
                int packets = 0;
                for (int i = 0; i < 3; i++) enc.Encode(nv12, i, (_, _) => packets++);
                enc.Flush((_, _) => packets++);
                if (packets == 0) throw new InvalidOperationException("aucun paquet produit");
                list.Add(c);
                Log.Info($"Encodeur disponible : {c.Name} ({c.Label})");
            }
            catch (Exception ex)
            {
                Log.Info($"Encodeur indisponible : {c.Name} — {(ex is UserFacingException u ? u.TechnicalDetail : ex.Message)}");
            }
        }
        Log.Info($"Détection des encodeurs terminée en {sw.ElapsedMilliseconds} ms");
        _available = list;
        _probedAdapter = gpu.Info.Name;
        return list;
    }

    /// <summary>
    /// Choisit l'encodeur : celui demandé s'il fonctionne, sinon le meilleur pour le codec voulu,
    /// sinon le meilleur H.264. Retourne aussi un message si un repli a eu lieu.
    /// </summary>
    public static (EncoderInfo Encoder, string? Warning) Choose(GraphicsDevice gpu, string requested, VideoCodec codec)
    {
        var available = GetAvailable(gpu);
        if (available.Count == 0)
            throw new UserFacingException("Aucun encodeur vidéo ne fonctionne sur ce PC. Mettez à jour le pilote de la carte graphique puis relancez ZunClip.");
        if (!string.IsNullOrEmpty(requested) && requested != "auto")
        {
            var exact = available.FirstOrDefault(e => e.Name == requested);
            if (exact != null) return (exact, null);
        }
        var best = available.Where(e => e.Codec == codec).OrderByDescending(e => e.Priority).FirstOrDefault();
        if (best != null)
        {
            string? warn = requested != "auto" && !string.IsNullOrEmpty(requested)
                ? $"L'encodeur « {requested} » ne fonctionne pas sur ce PC : {best.Label} est utilisé à la place." : null;
            return (best, warn);
        }
        var fallback = available.Where(e => e.Codec == VideoCodec.H264).OrderByDescending(e => e.Priority).FirstOrDefault() ?? available[0];
        return (fallback, $"Votre carte graphique ne sait pas encoder en {codec.ToString().ToUpperInvariant()} : {fallback.Label} est utilisé à la place.");
    }
}
