using ZunClip.Core.Encoders;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;

namespace ZunClip.Core.Buffer;

/// <summary>
/// Buffer circulaire de paquets compressés (vidéo + chaque piste audio).
/// On garde des GOP entiers : le buffer commence toujours par une image clé, pour qu'un clip
/// soit lisible dès sa première image. La durée réelle conservée est donc « durée demandée + ≤ 1 GOP ».
/// </summary>
public sealed class ReplayBuffer : IDisposable
{
    private readonly object _gate = new();
    private readonly PacketStorage _storage;
    private Queue<EncodedPacket>[] _queues = Array.Empty<Queue<EncodedPacket>>();
    private IReadOnlyList<StreamInfo> _streams = Array.Empty<StreamInfo>();
    private int _videoStream = -1;
    private long _newestHns = long.MinValue;
    private long _oldestHns = long.MaxValue;

    public long DurationHns { get; set; }
    public PacketStorage Storage => _storage;

    public ReplayBuffer(PacketStorage storage, TimeSpan duration)
    {
        _storage = storage;
        DurationHns = duration.Ticks;
    }

    /// <summary>Nouvelle « époque » (nouvel encodeur, nouvelle disposition des pistes) : le contenu précédent est vidé.</summary>
    public void Reset(IReadOnlyList<StreamInfo> streams, int videoStreamIndex)
    {
        lock (_gate)
        {
            ClearLocked();
            _streams = streams;
            _videoStream = videoStreamIndex;
            _queues = streams.Select(_ => new Queue<EncodedPacket>()).ToArray();
        }
    }

    public void Clear() { lock (_gate) ClearLocked(); }

    private void ClearLocked()
    {
        foreach (var q in _queues)
            while (q.Count > 0) _storage.Release(q.Dequeue().Data!);
        _newestHns = long.MinValue;
        _oldestHns = long.MaxValue;
    }

    /// <summary>Ajoute un paquet (appelé par les threads d'encodage).</summary>
    public void Add(EncodedPacket p, ReadOnlySpan<byte> data)
    {
        lock (_gate)
        {
            if (p.Stream < 0 || p.Stream >= _queues.Length) return;
            // Le buffer doit commencer par une image clé vidéo.
            if (p.Stream == _videoStream && _queues[_videoStream].Count == 0 && !p.IsKey) return;
            p.Data = _storage.Write(data);
            _queues[p.Stream].Enqueue(p);
            if (p.TimeHns > _newestHns) _newestHns = p.TimeHns;
            TrimLocked();
        }
    }

    private void TrimLocked()
    {
        if (_videoStream < 0) return;
        var vq = _queues[_videoStream];
        long limit = _newestHns - DurationHns;
        // On retire un GOP entier tant que le GOP suivant commence avant la limite.
        while (vq.Count > 0)
        {
            long nextKey = FindSecondKeyTime(vq);
            if (nextKey == long.MinValue || nextKey > limit) break;
            while (vq.Count > 0 && vq.Peek().TimeHns < nextKey) _storage.Release(vq.Dequeue().Data!);
        }
        _oldestHns = vq.Count > 0 ? vq.Peek().TimeHns : _newestHns;
        // Pistes audio : on garde un peu de marge avant la première image vidéo.
        long audioLimit = _oldestHns - HnsClock.PerSecond / 2;
        for (int s = 0; s < _queues.Length; s++)
        {
            if (s == _videoStream) continue;
            var q = _queues[s];
            while (q.Count > 0 && q.Peek().TimeHns < audioLimit) _storage.Release(q.Dequeue().Data!);
        }
    }

    // Cache de la position de la 2e image clé (évite de parcourir la file à chaque paquet).
    private EncodedPacket? _cachedFirst;
    private long _cachedSecondKey = long.MinValue;

    private long FindSecondKeyTime(Queue<EncodedPacket> vq)
    {
        var first = vq.Peek();
        if (ReferenceEquals(first, _cachedFirst) && _cachedSecondKey != long.MinValue) return _cachedSecondKey;
        bool skippedFirst = false;
        foreach (var p in vq)
        {
            if (!skippedFirst) { skippedFirst = true; continue; }
            if (p.IsKey) { _cachedFirst = first; _cachedSecondKey = p.TimeHns; return p.TimeHns; }
        }
        _cachedFirst = first; _cachedSecondKey = long.MinValue;
        return long.MinValue;
    }

    /// <summary>Durée actuellement disponible dans le buffer.</summary>
    public TimeSpan Available
    {
        get { lock (_gate) return _newestHns == long.MinValue || _oldestHns == long.MaxValue ? TimeSpan.Zero : TimeSpan.FromTicks(Math.Max(0, _newestHns - _oldestHns)); }
    }

    public long NewestHns { get { lock (_gate) return _newestHns; } }

    /// <summary>
    /// Instantané des <paramref name="length"/> dernières secondes (jusqu'à <paramref name="endHns"/>, ou la fin du buffer).
    /// Les paquets sont « épinglés » : ils restent lisibles même si le buffer avance pendant l'écriture du fichier.
    /// </summary>
    public ClipSnapshot? Snapshot(TimeSpan length, long endHns = long.MaxValue)
    {
        lock (_gate)
        {
            if (_videoStream < 0 || _queues[_videoStream].Count == 0) return null;
            long end = Math.Min(endHns, _newestHns);
            long wantStart = end - length.Ticks;
            var vq = _queues[_videoStream];
            // Dernière image clé avant (ou à) wantStart ; sinon la première du buffer.
            long startKey = vq.Peek().TimeHns;
            foreach (var p in vq)
            {
                if (p.TimeHns > wantStart) break;
                if (p.IsKey) startKey = p.TimeHns;
            }
            var perStream = new List<EncodedPacket>[_queues.Length];
            for (int s = 0; s < _queues.Length; s++)
            {
                var list = new List<EncodedPacket>();
                foreach (var p in _queues[s])
                {
                    if (p.TimeHns < startKey) continue;
                    if (p.TimeHns > end) break;
                    _storage.Pin(p.Data!);
                    list.Add(p);
                }
                perStream[s] = list;
            }
            return new ClipSnapshot(_storage, _streams, _videoStream, perStream, startKey, end);
        }
    }

    public void Dispose()
    {
        lock (_gate) ClearLocked();
        _storage.Dispose();
    }
}

/// <summary>Contenu figé d'un clip à écrire. À libérer (Dispose) une fois le fichier écrit.</summary>
public sealed class ClipSnapshot : IDisposable
{
    private readonly PacketStorage _storage;
    public IReadOnlyList<StreamInfo> Streams { get; }
    public int VideoStream { get; }
    public List<EncodedPacket>[] Packets { get; }
    public long StartHns { get; }
    public long EndHns { get; }
    private bool _disposed;

    internal ClipSnapshot(PacketStorage storage, IReadOnlyList<StreamInfo> streams, int videoStream, List<EncodedPacket>[] packets, long start, long end)
    {
        _storage = storage; Streams = streams; VideoStream = videoStream; Packets = packets; StartHns = start; EndHns = end;
    }

    public TimeSpan Duration => TimeSpan.FromTicks(EndHns - StartHns);

    public void Read(EncodedPacket p, Span<byte> dst) => _storage.Read(p.Data!, dst);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var list in Packets)
            foreach (var p in list) _storage.Unpin(p.Data!);
    }
}
