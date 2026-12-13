using System.Collections.Concurrent;
using System.Text;

namespace ZunClip.Core.Infrastructure;

public enum LogLevel { Debug, Info, Warn, Error }

/// <summary>
/// Journal de l'application : écrit dans un fichier texte avec rotation (5 fichiers de 5 Mo max).
/// L'écriture se fait sur un thread dédié pour ne jamais bloquer les threads temps réel (audio, vidéo).
/// </summary>
public static class Log
{
    private const long MaxFileSize = 5 * 1024 * 1024;
    private const int MaxFiles = 5;

    private static readonly BlockingCollection<string> Queue = new(new ConcurrentQueue<string>(), 20000);
    private static Thread? _writer;
    private static string? _path;

    public static string? Directory { get; private set; }
    public static string? CurrentFile => _path;
    public static LogLevel MinimumLevel { get; set; } = LogLevel.Info;

    /// <summary>Déclenché pour chaque entrée (niveau, message) : utilisé par l'interface.</summary>
    public static event Action<LogLevel, string>? EntryWritten;

    public static void Init(string directory)
    {
        if (_writer != null) return;
        Directory = directory;
        System.IO.Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "zunclip.log");
        Rotate(force: true);
        _writer = new Thread(WriterLoop) { IsBackground = true, Name = "Log", Priority = ThreadPriority.BelowNormal };
        _writer.Start();
        Info($"=== Démarrage {DateTime.Now:yyyy-MM-dd HH:mm:ss} — {Environment.OSVersion} — .NET {Environment.Version} ===");
    }

    public static void Debug(string msg) => Write(LogLevel.Debug, msg, null);
    public static void Info(string msg) => Write(LogLevel.Info, msg, null);
    public static void Warn(string msg, Exception? ex = null) => Write(LogLevel.Warn, msg, ex);
    public static void Error(string msg, Exception? ex = null) => Write(LogLevel.Error, msg, ex);

    public static void Write(LogLevel level, string msg, Exception? ex)
    {
        if (level < MinimumLevel) return;
        var sb = new StringBuilder(128);
        sb.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ')
          .Append(level switch { LogLevel.Debug => "DBG", LogLevel.Info => "INF", LogLevel.Warn => "AVR", _ => "ERR" })
          .Append(" [").Append(Thread.CurrentThread.Name ?? Environment.CurrentManagedThreadId.ToString()).Append("] ")
          .Append(msg);
        if (ex != null) sb.Append(" | ").Append(ex.GetType().Name).Append(": ").Append(ex.Message).AppendLine().Append(ex.StackTrace);
        var line = sb.ToString();
        if (_writer == null) Console.Error.WriteLine(line);
        else Queue.TryAdd(line);
        try { EntryWritten?.Invoke(level, msg); } catch { /* jamais d'exception depuis un abonné */ }
    }

    private static void WriterLoop()
    {
        StreamWriter? sw = null;
        try
        {
            foreach (var line in Queue.GetConsumingEnumerable())
            {
                try
                {
                    sw ??= new StreamWriter(new FileStream(_path!, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false));
                    sw.WriteLine(line);
                    if (Queue.Count == 0) sw.Flush();
                    if (sw.BaseStream.Length > MaxFileSize)
                    {
                        sw.Dispose(); sw = null;
                        Rotate(force: false);
                    }
                }
                catch
                {
                    sw?.Dispose(); sw = null;
                }
            }
        }
        finally { sw?.Dispose(); }
    }

    /// <summary>Décale zunclip.log → .1 → .2 … et supprime le plus ancien.</summary>
    private static void Rotate(bool force)
    {
        try
        {
            if (_path == null || !File.Exists(_path)) return;
            if (!force && new FileInfo(_path).Length < MaxFileSize) return;
            if (force && new FileInfo(_path).Length == 0) return;
            for (int i = MaxFiles - 1; i >= 1; i--)
            {
                var src = i == 1 ? _path : $"{_path}.{i - 1}";
                var dst = $"{_path}.{i}";
                if (File.Exists(dst)) File.Delete(dst);
                if (File.Exists(src)) File.Move(src, dst);
            }
        }
        catch { /* la rotation ne doit jamais empêcher le démarrage */ }
    }

    /// <summary>Attend que la file soit vidée (utile avant de quitter ou d'exporter les logs).</summary>
    public static void Flush(int timeoutMs = 2000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (Queue.Count > 0 && sw.ElapsedMilliseconds < timeoutMs) Thread.Sleep(10);
        Thread.Sleep(30);
    }
}
