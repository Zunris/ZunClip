using System.Buffers;
using System.Collections.Concurrent;
using System.Text.Json;
using ZunClip.Core.Encoders;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;
using ZunClip.Core.Mux;

namespace ZunClip.Core.Recording;

/// <summary>
/// Enregistrement long (sans limite de durée), écrit en continu dans un MKV.
/// L'écriture se fait sur un thread dédié : un disque lent ne ralentit jamais l'encodage.
/// Un fichier « témoin » permet de réparer l'enregistrement après un plantage ou une coupure de courant.
/// </summary>
public sealed class LiveRecording : IDisposable
{
    private readonly BlockingCollection<(EncodedPacket P, byte[] Buf, int Len)> _queue = new(new ConcurrentQueue<(EncodedPacket, byte[], int)>(), 30000);
    private readonly IReadOnlyList<StreamInfo> _streams;
    private readonly Thread _thread;
    private readonly string _recoveryFile;
    private MediaWriter? _writer;
    private long _startHns = -1;
    private long _lastHns;
    private int _dropped;

    public string Path { get; }
    public string Game { get; }
    public DateTime StartedAt { get; } = DateTime.Now;
    public Exception? Error { get; private set; }
    public long StartHns => _startHns;
    public TimeSpan Elapsed => _startHns < 0 ? TimeSpan.Zero : TimeSpan.FromTicks(Math.Max(0, _lastHns - _startHns));
    public long BytesWritten => _writer?.BytesWritten ?? 0;
    public event Action<Exception>? Failed;

    public LiveRecording(string path, IReadOnlyList<StreamInfo> streams, string gameName)
    {
        Path = path;
        Game = gameName;
        _streams = streams;
        Directory.CreateDirectory(AppPaths.RecoveryDir);
        _recoveryFile = System.IO.Path.Combine(AppPaths.RecoveryDir, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(_recoveryFile, JsonSerializer.Serialize(new RecoveryInfo(path, gameName, StartedAt)));
        _thread = new Thread(WriterLoop) { IsBackground = true, Name = "Écriture enregistrement", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public sealed record RecoveryInfo(string Path, string Game, DateTime Started);

    /// <summary>Reçoit un paquet du moteur (thread d'encodage) : copie rapide puis mise en file.</summary>
    public void Enqueue(EncodedPacket p, ReadOnlySpan<byte> data)
    {
        if (_queue.IsAddingCompleted) return;
        var buf = ArrayPool<byte>.Shared.Rent(data.Length);
        data.CopyTo(buf);
        if (!_queue.TryAdd((p, buf, data.Length)))
        {
            ArrayPool<byte>.Shared.Return(buf);
            if (_dropped++ % 100 == 0) Log.Warn("Enregistrement : le disque ne suit pas, des paquets sont perdus");
        }
    }

    private void WriterLoop()
    {
        try
        {
            foreach (var (p, buf, len) in _queue.GetConsumingEnumerable())
            {
                try
                {
                    if (_writer == null)
                    {
                        // On attend la première image clé vidéo pour commencer le fichier proprement.
                        if (p.Stream != 0 || !p.IsKey) continue;
                        _startHns = p.TimeHns;
                        _writer = new MediaWriter(Path, _streams, _startHns, live: true);
                        Log.Info($"Enregistrement démarré : {Path}");
                    }
                    if (Error == null) _writer.Write(p, buf.AsSpan(0, len));
                    if (p.TimeHns > _lastHns) _lastHns = p.TimeHns;
                }
                catch (Exception ex)
                {
                    if (Error == null)
                    {
                        Error = ex;
                        Log.Error("Écriture de l'enregistrement interrompue", ex);
                        try { Failed?.Invoke(ex); } catch { }
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buf); }
            }
        }
        finally
        {
            try { _writer?.Dispose(); } catch (Exception ex) { Log.Warn("Fermeture de l'enregistrement", ex); }
        }
    }

    /// <summary>Termine proprement le fichier (index, durée) et supprime le témoin de récupération.</summary>
    public void Stop()
    {
        _queue.CompleteAdding();
        _thread.Join();
        try { File.Delete(_recoveryFile); } catch { }
        Log.Info($"Enregistrement terminé : {Path} ({Elapsed:hh\\:mm\\:ss})");
    }

    public void Dispose()
    {
        if (!_queue.IsAddingCompleted) Stop();
        _queue.Dispose();
    }

    /// <summary>Enregistrements interrompus par un plantage, à réparer au démarrage.</summary>
    public static List<(string RecoveryFile, RecoveryInfo Info)> FindInterrupted()
    {
        var list = new List<(string, RecoveryInfo)>();
        if (!Directory.Exists(AppPaths.RecoveryDir)) return list;
        foreach (var f in Directory.GetFiles(AppPaths.RecoveryDir, "*.json"))
        {
            try
            {
                var info = JsonSerializer.Deserialize<RecoveryInfo>(File.ReadAllText(f));
                if (info != null && File.Exists(info.Path) && new FileInfo(info.Path).Length > 0) list.Add((f, info));
                else File.Delete(f);
            }
            catch { try { File.Delete(f); } catch { } }
        }
        return list;
    }
}
