using Microsoft.Win32.SafeHandles;

namespace ZunClip.Core.Buffer;

/// <summary>Référence vers les octets d'un paquet stocké (bloc RAM ou segment disque).</summary>
public sealed class PacketData
{
    internal readonly PacketStorage.Block Block;
    internal readonly long Offset;
    public readonly int Length;
    internal PacketData(PacketStorage.Block block, long offset, int length) { Block = block; Offset = offset; Length = length; }
}

/// <summary>
/// Stockage des paquets compressés du replay buffer.
/// Les paquets sont écrits à la suite dans de gros blocs (4 Mo en RAM, ~64 Mo sur disque) recyclés :
/// pas de fragmentation mémoire, même après des heures. Un bloc n'est libéré que lorsque tous ses
/// paquets ont quitté le buffer ET qu'aucune sauvegarde de clip en cours ne l'utilise (« épingles »).
/// </summary>
public abstract class PacketStorage : IDisposable
{
    internal abstract class Block
    {
        public long Used;
        public int Live;     // paquets encore présents dans le buffer
        public int Pins;     // sauvegardes en cours qui lisent ce bloc
        public bool Sealed;  // plus d'écriture possible
        public abstract long Capacity { get; }
    }

    protected readonly object Gate = new();
    private Block? _current;
    private long _bytesUsed;

    /// <summary>Octets actuellement occupés par des paquets vivants ou épinglés.</summary>
    public long BytesInUse { get { lock (Gate) return _bytesUsed; } }
    public abstract long BytesAllocated { get; }

    public PacketData Write(ReadOnlySpan<byte> data)
    {
        lock (Gate)
        {
            if (_current == null || _current.Used + data.Length > _current.Capacity)
            {
                if (_current != null) { _current.Sealed = true; TryRecycle(_current); }
                _current = NewBlock(data.Length);
            }
            var b = _current;
            long off = b.Used;
            WriteBytes(b, off, data);
            b.Used += data.Length;
            b.Live++;
            _bytesUsed += data.Length;
            return new PacketData(b, off, data.Length);
        }
    }

    public void Release(PacketData d)
    {
        lock (Gate)
        {
            d.Block.Live--;
            _bytesUsed -= d.Length;
            TryRecycle(d.Block);
        }
    }

    public void Pin(PacketData d) { lock (Gate) d.Block.Pins++; }

    public void Unpin(PacketData d)
    {
        lock (Gate) { d.Block.Pins--; TryRecycle(d.Block); }
    }

    /// <summary>Copie les octets du paquet dans <paramref name="dst"/> (taille ≥ Length). Le paquet doit être vivant ou épinglé.</summary>
    public abstract void Read(PacketData d, Span<byte> dst);

    private void TryRecycle(Block b)
    {
        if (b.Sealed && b.Live <= 0 && b.Pins <= 0) FreeBlock(b);
    }

    private protected abstract Block NewBlock(int minSize);
    private protected abstract void WriteBytes(Block b, long offset, ReadOnlySpan<byte> data);
    private protected abstract void FreeBlock(Block b);

    public abstract void Dispose();
}

/// <summary>Stockage en RAM : blocs de 4 Mo réutilisés (préserve le SSD).</summary>
public sealed class RamPacketStorage : PacketStorage
{
    private const int SlabSize = 4 * 1024 * 1024;
    private const int MaxSpare = 6;
    private readonly Stack<byte[]> _spare = new();
    private long _allocated;

    private sealed class RamBlock : Block
    {
        public readonly byte[] Buf;
        public RamBlock(byte[] buf) { Buf = buf; }
        public override long Capacity => Buf.Length;
    }

    public override long BytesAllocated { get { lock (Gate) return _allocated; } }

    private protected override Block NewBlock(int minSize)
    {
        if (minSize > SlabSize)
        {
            _allocated += minSize;
            return new RamBlock(GC.AllocateUninitializedArray<byte>(minSize));
        }
        if (_spare.Count > 0) return new RamBlock(_spare.Pop());
        _allocated += SlabSize;
        return new RamBlock(GC.AllocateUninitializedArray<byte>(SlabSize, pinned: false));
    }

    private protected override void WriteBytes(Block b, long offset, ReadOnlySpan<byte> data) =>
        data.CopyTo(((RamBlock)b).Buf.AsSpan((int)offset));

    private protected override void FreeBlock(Block b)
    {
        var buf = ((RamBlock)b).Buf;
        if (buf.Length == SlabSize && _spare.Count < MaxSpare) _spare.Push(buf);
        else _allocated -= buf.Length;
        b.Used = 0;
    }

    public override void Read(PacketData d, Span<byte> dst) =>
        ((RamBlock)d.Block).Buf.AsSpan((int)d.Offset, d.Length).CopyTo(dst);

    public override void Dispose() { lock (Gate) { _spare.Clear(); _allocated = 0; } }
}

/// <summary>
/// Stockage sur disque : segments de 64 Mo dans un dossier temporaire, supprimés dès qu'ils ne servent plus.
/// Idéal pour les buffers longs (10–20 min) sans consommer de RAM.
/// </summary>
public sealed class DiskPacketStorage : PacketStorage
{
    private const long SegmentSize = 64L * 1024 * 1024;
    private readonly string _dir;
    private int _counter;
    private long _allocated;

    private sealed class DiskBlock : Block
    {
        public readonly string Path;
        public readonly SafeFileHandle Handle;
        public readonly long Size;
        public DiskBlock(string path, long size)
        {
            Path = path; Size = size;
            Handle = File.OpenHandle(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete, FileOptions.DeleteOnClose);
        }
        public override long Capacity => Size;
    }

    public DiskPacketStorage(string directory)
    {
        _dir = Path.Combine(directory, $"session-{Environment.ProcessId}-{DateTime.Now:HHmmss}");
        Directory.CreateDirectory(_dir);
        CleanupOrphans(directory, _dir);
    }

    /// <summary>Supprime les segments laissés par une session précédente (plantage, coupure de courant).</summary>
    private static void CleanupOrphans(string root, string keep)
    {
        try
        {
            foreach (var d in Directory.GetDirectories(root, "session-*"))
                if (!string.Equals(d, keep, StringComparison.OrdinalIgnoreCase))
                    try { Directory.Delete(d, true); } catch { /* utilisé par une autre instance */ }
        }
        catch { }
    }

    public override long BytesAllocated { get { lock (Gate) return _allocated; } }

    private protected override Block NewBlock(int minSize)
    {
        long size = Math.Max(SegmentSize, minSize);
        _allocated += size;
        return new DiskBlock(Path.Combine(_dir, $"seg{++_counter:D6}.bin"), size);
    }

    private protected override void WriteBytes(Block b, long offset, ReadOnlySpan<byte> data)
    {
        try { RandomAccess.Write(((DiskBlock)b).Handle, data, offset); }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is 112 or 39)
        {
            throw new Infrastructure.UserFacingException("Le disque du buffer est plein : la capture est mise en pause. Libérez de l'espace ou passez le buffer en RAM.", ex.Message, ex);
        }
    }

    private protected override void FreeBlock(Block b)
    {
        var db = (DiskBlock)b;
        _allocated -= db.Size;
        db.Handle.Dispose();   // DeleteOnClose : le fichier disparaît
    }

    public override void Read(PacketData d, Span<byte> dst)
    {
        var span = dst[..d.Length];
        int read = 0;
        while (read < span.Length)
        {
            int n = RandomAccess.Read(((DiskBlock)d.Block).Handle, span[read..], d.Offset + read);
            if (n <= 0) throw new IOException("Segment de buffer tronqué");
            read += n;
        }
    }

    public override void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }
}
