using ZunClip.Core.Audio;
using ZunClip.Core.Buffer;
using ZunClip.Core.Config;
using ZunClip.Core.Encoders;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;

namespace ZunClip.Tests;

/// <summary>Replay buffer : durée conservée, coupe aux images clés, mémoire bornée, sauvegardes pendant l'écriture.</summary>
public class ReplayBufferTests : IDisposable
{
    private readonly List<StreamInfo> _streams;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "zunclip-tests-buffer-" + Guid.NewGuid().ToString("N")[..6]);

    public ReplayBufferTests()
    {
        // Deux « pistes » factices (les paramètres de codec ne servent pas au buffer).
        using var a = new AudioTrackEncoder(AudioCodec.Aac, 128, "v", true);
        using var b = new AudioTrackEncoder(AudioCodec.Aac, 128, "a", false);
        _streams = new() { a.StreamInfo, b.StreamInfo };
    }

    /// <summary>Simule <paramref name="seconds"/> s de flux : vidéo 60 i/s (GOP 1 s, 50 Ko/image clé, 8 Ko sinon), audio 1024 éch./48 kHz.</summary>
    private static void Feed(ReplayBuffer buf, double fromSeconds, double seconds)
    {
        var key = new byte[50_000];
        var frame = new byte[8_000];
        var audio = new byte[400];
        int startFrame = (int)(fromSeconds * 60);
        int frames = (int)(seconds * 60);
        long audioIdx = (long)(fromSeconds * 48000 / 1024);
        for (int f = startFrame; f < startFrame + frames; f++)
        {
            long t = f * HnsClock.PerSecond / 60;
            bool isKey = f % 60 == 0;
            buf.Add(new EncodedPacket { Stream = 0, Pts = f, Dts = f, Duration = 1, IsKey = isKey, TimeHns = t }, isKey ? key : frame);
            while (audioIdx * 1024 * HnsClock.PerSecond / 48000 <= t)
            {
                long at = audioIdx * 1024 * HnsClock.PerSecond / 48000;
                buf.Add(new EncodedPacket { Stream = 1, Pts = audioIdx * 1024, Dts = audioIdx * 1024, Duration = 1024, IsKey = true, TimeHns = at }, audio);
                audioIdx++;
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Garde_la_duree_demandee_et_borne_la_memoire(bool disk)
    {
        using PacketStorage storage = disk ? new DiskPacketStorage(_dir) : new RamPacketStorage();
        using var buf = new ReplayBuffer(storage, TimeSpan.FromSeconds(10));
        buf.Reset(_streams, 0);
        Feed(buf, 0, 60);
        double avail = buf.Available.TotalSeconds;
        Assert.InRange(avail, 10.0, 11.05);              // au plus un GOP de plus que demandé
        long expected = (long)(11 * (50_000 + 59 * 8_000) + 11 * 47 * 400);
        Assert.InRange(storage.BytesInUse, expected * 0.85, expected * 1.1);
        long allocatedAfter60 = storage.BytesAllocated;
        Feed(buf, 60, 120);                              // 2 minutes de plus : la mémoire ne grossit pas
        Assert.True(storage.BytesAllocated <= allocatedAfter60 + 8 * 1024 * 1024, $"{storage.BytesAllocated} > {allocatedAfter60}");
    }

    [Fact]
    public void Un_clip_commence_sur_une_image_cle_et_contient_l_audio()
    {
        using var storage = new RamPacketStorage();
        using var buf = new ReplayBuffer(storage, TimeSpan.FromSeconds(30));
        buf.Reset(_streams, 0);
        Feed(buf, 0, 20.5);
        using var snap = buf.Snapshot(TimeSpan.FromSeconds(5))!;
        Assert.True(snap.Packets[0][0].IsKey);
        Assert.InRange(snap.Duration.TotalSeconds, 5.0, 6.0);
        Assert.Equal(snap.StartHns, snap.Packets[0][0].TimeHns);
        // l'audio couvre tout le clip
        Assert.True(snap.Packets[1].First().TimeHns - snap.StartHns < HnsClock.PerSecond * 0.03);
        Assert.True(snap.EndHns - snap.Packets[1].Last().TimeHns < HnsClock.PerSecond * 0.03);
    }

    [Fact]
    public void Un_clip_reste_lisible_pendant_que_le_buffer_avance()
    {
        using var storage = new RamPacketStorage();
        using var buf = new ReplayBuffer(storage, TimeSpan.FromSeconds(5));
        buf.Reset(_streams, 0);
        Feed(buf, 0, 10);
        var snap = buf.Snapshot(TimeSpan.FromSeconds(5))!;
        var first = snap.Packets[0][0];
        Feed(buf, 10, 30);                                // le buffer a complètement tourné
        var data = new byte[first.Data!.Length];
        snap.Read(first, data);                            // les blocs épinglés n'ont pas été réutilisés
        Assert.Equal(50_000, data.Length);
        long before = storage.BytesInUse;
        snap.Dispose();
        Feed(buf, 40, 2);
        Assert.True(storage.BytesAllocated < 64L * 1024 * 1024);
        Assert.True(before > 0);
    }

    [Fact]
    public void Plusieurs_sauvegardes_simultanees()
    {
        using var storage = new RamPacketStorage();
        using var buf = new ReplayBuffer(storage, TimeSpan.FromSeconds(20));
        buf.Reset(_streams, 0);
        Feed(buf, 0, 25);
        var snaps = Enumerable.Range(0, 5).Select(i => buf.Snapshot(TimeSpan.FromSeconds(3 + i))!).ToList();
        Feed(buf, 25, 5);
        Assert.All(snaps, s => Assert.True(s.Packets[0].Count > 0));
        foreach (var s in snaps) s.Dispose();
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }
}
