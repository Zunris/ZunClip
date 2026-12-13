namespace ZunClip.Core.Infrastructure;

/// <summary>
/// Emplacements des fichiers de l'application.
/// Mode installé : config dans %APPDATA%\ZunClip, données locales dans %LOCALAPPDATA%\ZunClip.
/// Mode portable : si un fichier « portable.txt » est à côté de l'exécutable, tout va dans .\data.
/// </summary>
public static class AppPaths
{
    public const string AppFolderName = "ZunClip";
    public const string ProductName = "ZunClip";

    public static string AppDir { get; } = AppContext.BaseDirectory;

    public static bool IsPortable { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt"));

    public static string ConfigDir { get; } = IsPortable
        ? Path.Combine(AppDir, "data")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppFolderName);

    public static string LocalDir { get; } = IsPortable
        ? Path.Combine(AppDir, "data")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolderName);

    public static string ConfigFile => Path.Combine(ConfigDir, "config.json");
    public static string LogDir => Path.Combine(LocalDir, "logs");
    public static string CacheDir => Path.Combine(LocalDir, "cache");
    public static string ThumbDir => Path.Combine(CacheDir, "miniatures");
    public static string ProxyDir => Path.Combine(CacheDir, "apercus");
    public static string ProjectsDir => Path.Combine(LocalDir, "projets");
    public static string LibraryDb => Path.Combine(LocalDir, "bibliotheque.db");
    public static string DefaultBufferDir => Path.Combine(LocalDir, "buffer");
    public static string RecoveryDir => Path.Combine(LocalDir, "recuperation");
    public static string ModelsDir => Path.Combine(LocalDir, "modeles");

    public static string DefaultClipsDir
    {
        get
        {
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            return Path.Combine(string.IsNullOrEmpty(videos) ? AppDir : videos, ProductName);
        }
    }

    /// <summary>Dossier contenant ffmpeg.exe et les DLL FFmpeg (à côté de l'exe, ou dans tools\ffmpeg\bin en développement).</summary>
    public static string FfmpegBinDir
    {
        get
        {
            var local = Path.Combine(AppDir, "ffmpeg");
            if (File.Exists(Path.Combine(local, "ffmpeg.exe"))) return local;
            // Développement : on remonte l'arborescence pour trouver tools\ffmpeg\bin
            var dir = new DirectoryInfo(AppDir);
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, "tools", "ffmpeg", "bin");
                if (File.Exists(Path.Combine(candidate, "ffmpeg.exe"))) return candidate;
                dir = dir.Parent;
            }
            return local;
        }
    }

    public static string FfmpegExe => Path.Combine(FfmpegBinDir, "ffmpeg.exe");
    public static string FfprobeExe => Path.Combine(FfmpegBinDir, "ffprobe.exe");

    public static void EnsureCreated()
    {
        foreach (var d in new[] { ConfigDir, LocalDir, LogDir, CacheDir, ThumbDir, ProxyDir, ProjectsDir, RecoveryDir })
            Directory.CreateDirectory(d);
    }
}
