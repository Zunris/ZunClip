using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;

namespace ZunClip.Core.Recording;

/// <summary>
/// Récupération des enregistrements interrompus (plantage, coupure de courant, arrêt forcé).
/// Le MKV est écrit en continu par blocs : tout ce qui a été écrit avant l'interruption est lisible.
/// Au démarrage suivant, le fichier est converti en MP4 (copie sans perte) et rangé dans la bibliothèque.
/// </summary>
public static class Recovery
{
    public sealed record Recovered(string Path, string Game, DateTime Started, double Duration);

    public static async Task<List<Recovered>> RecoverAllAsync(bool toMp4)
    {
        var result = new List<Recovered>();
        foreach (var (file, info) in LiveRecording.FindInterrupted())
        {
            try
            {
                string final = info.Path;
                if (toMp4)
                {
                    var mp4 = Path.ChangeExtension(info.Path, ".mp4");
                    if (File.Exists(mp4)) mp4 = Path.Combine(Path.GetDirectoryName(mp4)!, Path.GetFileNameWithoutExtension(mp4) + " (récupéré).mp4");
                    if (await FfmpegProcess.RemuxAsync(info.Path, mp4)) { File.Delete(info.Path); final = mp4; }
                }
                double duration = 0;
                var probe = await FfmpegProcess.RunAsync(new[] { "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", final }, exe: "ffprobe");
                if (probe.Ok) double.TryParse(probe.StdOut.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out duration);
                result.Add(new Recovered(final, info.Game, info.Started, duration));
                Log.Info($"Enregistrement interrompu récupéré : {final} ({duration:0} s)");
            }
            catch (Exception ex) { Log.Warn($"Récupération de {info.Path} impossible", ex); }
            finally { try { File.Delete(file); } catch { } }
        }
        return result;
    }
}
