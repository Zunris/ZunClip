using System.Diagnostics;

namespace ZunClip.Core.Infrastructure;

/// <summary>
/// Horloge maîtresse unique de l'application, en unités de 100 ns (« hns »), basée sur QueryPerformanceCounter.
/// Windows horodate déjà les images WGC et les paquets WASAPI dans cette même base :
/// c'est ce qui garantit la synchronisation audio/vidéo, même sur des heures d'enregistrement.
/// </summary>
public static class HnsClock
{
    private static readonly long Freq = Stopwatch.Frequency;

    public const long PerSecond = 10_000_000;
    public const long PerMillisecond = 10_000;

    /// <summary>Instant présent en unités de 100 ns.</summary>
    public static long Now => FromQpc(Stopwatch.GetTimestamp());

    /// <summary>Convertit une valeur brute QPC en unités de 100 ns, sans perte de précision.</summary>
    public static long FromQpc(long qpc)
    {
        if (Freq == PerSecond) return qpc;
        long whole = qpc / Freq;
        long rest = qpc % Freq;
        return whole * PerSecond + rest * PerSecond / Freq;
    }

    public static double ToSeconds(long hns) => hns / (double)PerSecond;
    public static long FromSeconds(double s) => (long)Math.Round(s * PerSecond);
}
