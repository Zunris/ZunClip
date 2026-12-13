using System.Diagnostics;
using System.Globalization;
using System.Text;
using ZunClip.Core.Infrastructure;

namespace ZunClip.Core.Media;

/// <summary>
/// Lance ffmpeg.exe / ffprobe.exe (même build LGPL que les DLL) pour les traitements hors temps réel :
/// conversion MP4, miniatures, export, montage. Priorité basse pour ne pas gêner un jeu en cours.
/// </summary>
public static class FfmpegProcess
{
    public sealed record Result(int ExitCode, string StdErr, string StdOut)
    {
        public bool Ok => ExitCode == 0;
        /// <summary>Dernières lignes d'erreur utiles pour l'utilisateur / les logs.</summary>
        public string ErrorSummary => string.Join(" | ", StdErr.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(3));
    }

    /// <summary>
    /// Exécute ffmpeg avec les arguments donnés. <paramref name="totalSeconds"/> permet de calculer la progression (0–1).
    /// </summary>
    public static async Task<Result> RunAsync(IEnumerable<string> args, double totalSeconds = 0, Action<double>? progress = null,
                                              CancellationToken ct = default, bool lowPriority = true, string exe = "ffmpeg", string? workDir = null)
    {
        var psi = new ProcessStartInfo(exe == "ffprobe" ? AppPaths.FfprobeExe : AppPaths.FfmpegExe)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
        };
        if (workDir != null) psi.WorkingDirectory = workDir;
        if (exe == "ffmpeg") { psi.ArgumentList.Add("-hide_banner"); psi.ArgumentList.Add("-nostdin"); psi.ArgumentList.Add("-y"); }
        if (exe == "ffmpeg" && progress != null) { psi.ArgumentList.Add("-progress"); psi.ArgumentList.Add("pipe:1"); psi.ArgumentList.Add("-nostats"); }
        foreach (var a in args) psi.ArgumentList.Add(a);

        Log.Debug($"{exe} {string.Join(' ', psi.ArgumentList.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}");
        using var p = new Process { StartInfo = psi };
        var err = new StringBuilder();
        var outSb = new StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (err) { if (err.Length < 64_000) err.AppendLine(e.Data); } };
        p.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            if (progress != null && totalSeconds > 0 && e.Data.StartsWith("out_time_us=", StringComparison.Ordinal)
                && long.TryParse(e.Data.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out long us))
                progress(Math.Clamp(us / 1e6 / totalSeconds, 0, 1));
            else if (progress == null) lock (outSb) outSb.AppendLine(e.Data);
        };
        if (!p.Start()) throw new UserFacingException("Impossible de lancer FFmpeg. Réinstallez ZunClip.");
        try { if (lowPriority) p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        p.BeginErrorReadLine();
        p.BeginOutputReadLine();
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        p.WaitForExit();
        var result = new Result(p.ExitCode, err.ToString(), outSb.ToString());
        if (!result.Ok) Log.Warn($"{exe} a échoué (code {p.ExitCode}) : {result.ErrorSummary}");
        progress?.Invoke(1);
        return result;
    }

    public static Task<Result> RunAsync(params string[] args) => RunAsync(args, 0, null);

    /// <summary>Remux sans perte (copie des flux) vers un autre conteneur, toutes les pistes conservées.</summary>
    public static async Task<bool> RemuxAsync(string input, string output, CancellationToken ct = default)
    {
        var r = await RunAsync(new[] { "-i", input, "-map", "0", "-c", "copy", "-strict", "experimental", "-movflags", "+faststart", output }, 0, null, ct);
        if (!r.Ok) { try { File.Delete(output); } catch { } }
        return r.Ok;
    }

    public static string Inv(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
}
