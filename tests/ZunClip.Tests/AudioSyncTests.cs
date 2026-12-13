using ZunClip.Core.Audio;
using ZunClip.Core.Infrastructure;

namespace ZunClip.Tests;

/// <summary>Synchronisation audio : tampon sur ligne de temps absolue et correction de dérive des horloges.</summary>
public class AudioSyncTests
{
    [Fact]
    public void Ring_accepte_les_positions_negatives_et_additionne_les_sources()
    {
        var ring = new AudioRing(4800);
        ring.Seek(-1000);
        var a = Enumerable.Repeat(0.25f, 200).ToArray();   // 100 échantillons stéréo
        ring.Write(-950, a);
        ring.Write(-950, a);                               // deuxième flux au même endroit : addition
        var dst = new float[200 * 2];
        ring.ReadAndClear(dst, 200);
        Assert.Equal(0f, dst[0]);                            // −1000 : rien écrit → silence
        Assert.Equal(0.5f, dst[50 * 2], 5);                 // −950 : 0,25 + 0,25
        Assert.Equal(0.5f, dst[149 * 2 + 1], 5);
        Assert.Equal(0f, dst[150 * 2]);                      // après le bloc : silence
        Assert.Equal(-800, ring.ReadPosition);
    }

    [Fact]
    public void Ring_ignore_les_donnees_arrivees_trop_tard()
    {
        var ring = new AudioRing(4800);
        ring.Seek(0);
        ring.ReadAndClear(new float[960], 480);
        ring.Write(400, Enumerable.Repeat(1f, 200).ToArray()); // 100 échantillons dont 80 déjà lus
        Assert.Equal(80, ring.DroppedLate);
        var dst = new float[40];
        ring.ReadAndClear(dst, 20);
        Assert.All(dst, v => Assert.Equal(1f, v));
    }

    /// <summary>
    /// Simule une heure de capture d'une carte son dont l'horloge dérive par rapport à l'horloge maîtresse,
    /// avec de la gigue sur les horodatages : la position audio doit rester calée à moins de 2 ms.
    /// </summary>
    [Theory]
    [InlineData(0.0)]
    [InlineData(+200.0)]     // carte son 200 ppm trop rapide (cas courant : ±50 à 300 ppm)
    [InlineData(-300.0)]
    [InlineData(+2000.0)]    // 0,2 % : source qui « perd » des échantillons (vu sur le process loopback)
    [InlineData(-2000.0)]
    public void Placer_reste_cale_sur_une_heure(double ppm)
    {
        var placer = new TimelinePlacer();
        var rnd = new Random(42);
        const int packet = 480;
        double deviceRate = 48000 * (1 + ppm / 1e6);          // échantillons produits par seconde réelle
        double realTime = 0;                                   // en secondes
        double maxErrMs = 0, lastErrMs = 0;
        long totalOut = 0;
        long firstPos = long.MinValue;
        var buf = new float[packet * 2 * 2];
        for (int i = 0; i < 3600 * 100; i++)
        {
            // horodatage QPC avec gigue de ±1 ms
            double jitter = (rnd.NextDouble() - 0.5) * 0.002;
            long ts = (long)((realTime + jitter) * HnsClock.PerSecond);
            var (pos, adj) = placer.Place(ts, packet, false);
            if (firstPos == long.MinValue) firstPos = pos;
            int n = TimelinePlacer.ApplyAdjust(buf, packet, adj);
            // erreur = position où l'on écrit vs position « vraie » de cet instant
            double errMs = (pos - realTime * 48000) / 48.0;
            if (i > 1000) maxErrMs = Math.Max(maxErrMs, Math.Abs(errMs));
            lastErrMs = errMs;
            totalOut += n;
            realTime += packet / deviceRate;
        }
        Assert.True(maxErrMs < 3.0, $"écart max {maxErrMs:0.00} ms (dérive {ppm} ppm)");
        Assert.True(Math.Abs(lastErrMs) < 2.0, $"écart final {lastErrMs:0.00} ms");
        Assert.Equal(0, placer.Resyncs);
    }

    [Fact]
    public void Placer_se_recale_apres_une_coupure()
    {
        var placer = new TimelinePlacer();
        placer.Place(0, 480, false);
        placer.Place(100_000, 480, false);                           // 10 ms plus tard : continu
        var (pos, _) = placer.Place(5 * HnsClock.PerSecond, 480, false); // 5 s de trou (périphérique débranché)
        Assert.Equal(240000, pos);
        Assert.Equal(1, placer.Resyncs);
        var (pos2, _) = placer.Place(5 * HnsClock.PerSecond, 480, true); // discontinuité signalée par Windows
        Assert.Equal(240000, pos2);
    }

    [Theory]
    [InlineData(480, 1)]
    [InlineData(480, -1)]
    [InlineData(480, 9)]
    [InlineData(480, -9)]
    public void Etirement_conserve_le_niveau(int frames, int adjust)
    {
        var buf = new float[(frames + 20) * 2];
        for (int i = 0; i < frames * 2; i++) buf[i] = 0.5f;
        int n = TimelinePlacer.ApplyAdjust(buf, frames, adjust);
        Assert.Equal(frames + adjust, n);
        for (int i = 0; i < n * 2; i++) Assert.Equal(0.5f, buf[i], 5);
    }

    [Fact]
    public void Etirement_d_une_rampe_reste_monotone()
    {
        const int frames = 480;
        var buf = new float[(frames + 10) * 2];
        for (int i = 0; i < frames; i++) { buf[2 * i] = i; buf[2 * i + 1] = -i; }
        int n = TimelinePlacer.ApplyAdjust(buf, frames, 5);
        Assert.Equal(0f, buf[0]);
        Assert.Equal(frames - 1, buf[(n - 1) * 2], 3);
        for (int i = 1; i < n; i++) Assert.True(buf[2 * i] > buf[2 * (i - 1)]);
    }
}
