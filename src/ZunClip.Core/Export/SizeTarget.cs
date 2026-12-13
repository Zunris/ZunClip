namespace ZunClip.Core.Export;

/// <summary>Résultat du calcul « taille cible » (Discord 10/25/50/500 Mo).</summary>
public sealed record SizePlan(int Width, int Height, int Fps, int VideoKbps, int AudioKbps, string? Warning)
{
    public double EstimatedMb(double seconds, int audioTracks = 1) => (VideoKbps + AudioKbps * audioTracks) * 1000.0 / 8 * seconds / 1_000_000;
}

/// <summary>
/// Calcule résolution, FPS et débits pour qu'un export tienne dans une taille donnée.
/// Principe : budget = taille × 96 % (marge pour le conteneur et la régulation de débit) ;
/// on garde la plus grande résolution (puis les FPS les plus hauts) qui laisse assez de bits par pixel
/// pour une image propre. Les Mo de Discord sont comptés en millions d'octets : la marge couvre aussi
/// l'écart avec les Mio.
/// </summary>
public static class SizeTarget
{
    public const double Safety = 0.96;

    /// <summary>Bits par pixel minimum pour une image correcte selon le codec (jeu vidéo, mouvement rapide).</summary>
    public static double MinBitsPerPixel(string codec) => codec switch
    {
        "av1" => 0.028,
        "hevc" => 0.034,
        "vp9" => 0.036,
        _ => 0.045,
    };

    public static SizePlan Compute(double durationSec, double targetMb, int srcW, int srcH, double srcFps, string codec = "h264", int audioKbpsWanted = 128, int audioTracks = 1)
    {
        if (durationSec <= 0) durationSec = 0.1;
        double totalKbps = targetMb * 1_000_000 * 8 * Safety / durationSec / 1000;
        int tracks = Math.Max(audioTracks, 0);
        // Audio : 128 kb/s idéal, jamais plus de 12 % du budget, jamais moins de 48 kb/s.
        int audio = tracks == 0 ? 0 : (int)Math.Clamp(Math.Min(audioKbpsWanted, totalKbps * 0.12 / tracks), 48, 320);
        double video = totalKbps - audio * tracks;
        string? warning = null;
        if (video < 150)
        {
            warning = $"Le clip est trop long pour {targetMb:0} Mo : la qualité sera très basse. Raccourcissez-le pour un meilleur résultat.";
            video = Math.Max(video, 60);
        }

        int fpsSrc = (int)Math.Round(srcFps <= 0 ? 60 : srcFps);
        var fpsOptions = new List<int> { Math.Min(fpsSrc, 60) };
        if (fpsOptions[0] > 30) fpsOptions.Add(30);
        double aspect = srcH > 0 ? srcW / (double)srcH : 16.0 / 9;
        var heights = new[] { 2160, 1440, 1080, 900, 720, 540, 480, 360, 240 }.Where(h => h <= srcH).ToList();
        if (heights.Count == 0 || heights[0] != srcH) heights.Insert(0, srcH);
        double minBpp = MinBitsPerPixel(codec);

        foreach (var h in heights)
            foreach (var fps in fpsOptions)
            {
                int w = Even(h * aspect);
                double bpp = video * 1000 / (w * (double)h * fps);
                if (bpp >= minBpp)
                    return new SizePlan(w, Even(h), fps, (int)video, audio, warning);
            }
        int lastH = heights[^1];
        return new SizePlan(Even(lastH * aspect), Even(lastH), fpsOptions[^1], (int)video, audio,
            warning ?? "Pour cette taille, la vidéo sera en basse résolution.");
    }

    private static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);
}
