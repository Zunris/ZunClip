using System.Text.Json;
using System.Text.Json.Serialization;
using ZunClip.Core.Infrastructure;

namespace ZunClip.Core.Config;

/// <summary>
/// Chargement / sauvegarde de la configuration (JSON lisible, commentaires acceptés).
/// La sauvegarde est atomique (fichier temporaire puis remplacement) pour ne jamais corrompre la config.
/// </summary>
public static class ConfigStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static readonly object Gate = new();

    public static AppConfig Load()
    {
        lock (Gate)
        {
            var path = AppPaths.ConfigFile;
            if (!File.Exists(path))
            {
                var fresh = new AppConfig();
                Normalize(fresh);
                Save(fresh);
                return fresh;
            }
            try
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), Json) ?? new AppConfig();
                Normalize(cfg);
                return cfg;
            }
            catch (Exception ex)
            {
                // Config illisible : on la met de côté (pour ne rien perdre) et on repart des valeurs par défaut.
                var backup = path + $".illisible-{DateTime.Now:yyyyMMdd-HHmmss}";
                try { File.Copy(path, backup, true); } catch { }
                Log.Error($"Configuration illisible, sauvegardée dans {backup}. Réglages par défaut utilisés.", ex);
                var fresh = new AppConfig();
                Normalize(fresh);
                return fresh;
            }
        }
    }

    public static void Save(AppConfig cfg)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(AppPaths.ConfigDir);
            var tmp = AppPaths.ConfigFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(cfg, Json));
            File.Move(tmp, AppPaths.ConfigFile, overwrite: true);
        }
    }

    public static AppConfig Clone(AppConfig cfg) =>
        JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(cfg, Json), Json)!;

    /// <summary>Export vers un fichier choisi (pour changer de PC).</summary>
    public static void Export(AppConfig cfg, string path) => File.WriteAllText(path, JsonSerializer.Serialize(cfg, Json));

    /// <summary>Import depuis un fichier : valide le contenu, conserve les chemins locaux s'ils n'existent pas sur ce PC.</summary>
    public static AppConfig Import(string path, AppConfig current)
    {
        AppConfig imported;
        try { imported = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), Json) ?? throw new InvalidDataException(); }
        catch (Exception ex) { throw new UserFacingException("Ce fichier n'est pas une configuration valide de ZunClip.", ex.Message, ex); }
        if (!string.IsNullOrEmpty(imported.Library.RootFolder) && !Directory.Exists(Path.GetPathRoot(imported.Library.RootFolder) ?? ""))
            imported.Library.RootFolder = current.Library.RootFolder;
        if (!string.IsNullOrEmpty(imported.Buffer.DiskFolder) && !Directory.Exists(Path.GetPathRoot(imported.Buffer.DiskFolder) ?? ""))
            imported.Buffer.DiskFolder = current.Buffer.DiskFolder;
        imported.Capture.MonitorDevice = "";   // les écrans diffèrent d'un PC à l'autre
        imported.Capture.Adapter = "";
        Normalize(imported);
        return imported;
    }

    /// <summary>Remet les valeurs hors limites dans des bornes raisonnables.</summary>
    public static void Normalize(AppConfig c)
    {
        c.Video.Fps = Math.Clamp(c.Video.Fps, 10, 360);
        c.Video.BitrateKbps = Math.Clamp(c.Video.BitrateKbps, 500, 500_000);
        c.Video.Quality = Math.Clamp(c.Video.Quality, 0, 51);
        c.Video.GopSeconds = Math.Clamp(c.Video.GopSeconds, 1, 10);
        c.Video.CustomWidth = Math.Clamp(c.Video.CustomWidth / 2 * 2, 128, 8192);
        c.Video.CustomHeight = Math.Clamp(c.Video.CustomHeight / 2 * 2, 128, 8192);
        c.Buffer.DurationSeconds = Math.Clamp(c.Buffer.DurationSeconds, 10, 20 * 60);
        c.Buffer.SaveAfterSeconds = Math.Clamp(c.Buffer.SaveAfterSeconds, 0, 120);
        c.Buffer.DefaultClipSeconds = Math.Clamp(c.Buffer.DefaultClipSeconds, 0, 20 * 60);
        c.Audio.BitrateKbps = Math.Clamp(c.Audio.BitrateKbps, 64, 512);
        if (string.IsNullOrWhiteSpace(c.Library.RootFolder)) c.Library.RootFolder = AppPaths.DefaultClipsDir;
        if (string.IsNullOrWhiteSpace(c.Library.NamingPattern)) c.Library.NamingPattern = "{jeu}_{date}_{heure}";
        if (c.Audio.Sources.Count == 0) c.Audio.Sources = AudioSourceConfig.Defaults();
        if (c.Version < 2)
        {
            // Pistes renommées comme dans SteelSeries Sonar (Game, Chat, Mic, Aux) et piste Aux activée.
            foreach (var s in c.Audio.Sources)
            {
                switch (s.Id, s.Name)
                {
                    case ("jeu", "Jeu"): s.Name = "Game"; break;
                    case ("discord", "Discord"): s.Name = "Chat"; break;
                    case ("micro", "Micro"): s.Name = "Mic"; break;
                    case ("systeme", "Reste du PC"): s.Name = "Aux"; s.Enabled = true; s.InMix = false; s.ApplySmartAux(); break;
                }
            }
            c.Version = 2;
        }
        if (c.Version < 3)
        {
            // Mises à jour automatiques activées (demandé : ZunClip doit se mettre à jour tout seul).
            c.General.CheckForUpdates = true;
            c.Version = 3;
        }
        if (c.Version < 4)
        {
            // Le son de confirmation se retrouvait dans les clips : coupé (réactivable dans Général).
            c.Notifications.Sound = false;
            c.Version = 4;
        }
        foreach (var s in c.Audio.Sources)
        {
            s.GainDb = Math.Clamp(s.GainDb, -60, 36);
            s.OutputDeviceId ??= "";
            if (string.IsNullOrWhiteSpace(s.Id)) s.Id = Guid.NewGuid().ToString("N")[..8];
        }
        if (c.Hotkeys.Count == 0) c.Hotkeys = HotkeyBinding.Defaults();
        // Actions ajoutées dans une version récente : présentes (désactivées) pour pouvoir leur donner une touche
        foreach (var d in HotkeyBinding.Defaults())
            if (!c.Hotkeys.Any(h => h.Action == d.Action)) c.Hotkeys.Add(new HotkeyBinding { Action = d.Action, Keys = d.Keys, Seconds = d.Seconds, Enabled = false });
        // Nom lisible des touches (« VKDE » → « ² » sur un clavier AZERTY)
        foreach (var h in c.Hotkeys)
            if (h.Keys.Contains("VK", StringComparison.OrdinalIgnoreCase) && Hotkeys.HotkeyManager.Parse(h.Keys) is { IsKeyboard: true } k) h.Keys = k.Display;
        if (c.Api.Port is < 1024 or > 65535) c.Api.Port = 47920;
    }
}
