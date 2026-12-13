using System.Text.Json.Serialization;

namespace ZunClip.Core.Config;

// Tous les réglages de l'application. Sérialisés en JSON dans %APPDATA%\ZunClip\config.json.
// Les valeurs par défaut ci-dessous sont celles d'une première installation.

public enum CaptureMode { Monitor, Window, ActiveGame, Region }
public enum CaptureMethod { Auto, Wgc, Dxgi }
public enum HdrMode { ToneMapToSdr, KeepHdr }
public enum VideoCodec { H264, Hevc, Av1 }
public enum RateControl { Cbr, Vbr, Cqp }
public enum QualityPreset { Light, Balanced, Max, Lossless, Custom }
public enum BufferStorage { Ram, Disk }
public enum BatteryBehavior { Nothing, ReduceQuality, Pause }
public enum AudioCodec { Aac, Opus, Flac }
public enum AudioSourceKind { OutputDevice, InputDevice, Application, ActiveGame, SystemExceptSelf }
public enum MaskStyle { Black, Blur }
public enum HotkeyAction { SaveClip, ToggleRecording, Screenshot, Marker, ToggleMic, ToggleBuffer, ToggleDesktopCapture }
public enum ThemeMode { Dark, Light }

public sealed class AppConfig
{
    public int Version { get; set; } = 1;
    public GeneralConfig General { get; set; } = new();
    public CaptureConfig Capture { get; set; } = new();
    public VideoConfig Video { get; set; } = new();
    public BufferConfig Buffer { get; set; } = new();
    public AudioConfig Audio { get; set; } = new();
    public List<HotkeyBinding> Hotkeys { get; set; } = HotkeyBinding.Defaults();
    public LibraryConfig Library { get; set; } = new();
    public PrivacyConfig Privacy { get; set; } = new();
    public GamesConfig Games { get; set; } = new();
    public NotificationConfig Notifications { get; set; } = new();
    public ApiConfig Api { get; set; } = new();
    public UiConfig Ui { get; set; } = new();
    public ShareConfig Share { get; set; } = new();
    public List<Export.ExportPreset> CustomExportPresets { get; set; } = new();
}

public sealed class GeneralConfig
{
    /// <summary>Priorité du processus : basse par défaut pour laisser le maximum au jeu.</summary>
    public bool LowProcessPriority { get; set; } = true;
    /// <summary>Mode « PC faible » : capture à 30 FPS max, 720p max, preset d'encodage rapide.</summary>
    public bool LowEndMode { get; set; } = false;
    public BatteryBehavior OnBattery { get; set; } = BatteryBehavior.ReduceQuality;
    public bool ShowPerformanceOverlay { get; set; } = false;
    /// <summary>
    /// Mises à jour automatiques : demande à GitHub s'il existe une nouvelle version (aucune donnée personnelle envoyée).
    /// Désactivable dans Paramètres, À propos.
    /// </summary>
    public bool CheckForUpdates { get; set; } = true;
    public bool PauseOnLock { get; set; } = true;
}

public sealed class CaptureConfig
{
    /// <summary>Jeu uniquement par défaut : la fenêtre du jeu, jamais le bureau.</summary>
    public CaptureMode Mode { get; set; } = CaptureMode.ActiveGame;
    /// <summary>Nom GDI de l'écran (\\.\DISPLAY1). Vide = écran principal.</summary>
    public string MonitorDevice { get; set; } = "";
    /// <summary>Fenêtre ciblée : nom de l'exécutable (ex. « valorant.exe »), et éventuellement une partie du titre.</summary>
    public string WindowExe { get; set; } = "";
    public string WindowTitle { get; set; } = "";
    /// <summary>Zone personnalisée, en pixels relatifs à l'écran choisi.</summary>
    public int RegionX { get; set; }
    public int RegionY { get; set; }
    public int RegionWidth { get; set; } = 1280;
    public int RegionHeight { get; set; } = 720;
    public CaptureMethod Method { get; set; } = CaptureMethod.Auto;
    public bool CaptureCursor { get; set; } = true;
    public HdrMode Hdr { get; set; } = HdrMode.ToneMapToSdr;
    /// <summary>Carte graphique pour la capture et l'encodage : vide = automatique (meilleur encodeur).</summary>
    public string Adapter { get; set; } = "";
    public WebcamConfig Webcam { get; set; } = new();
}

public sealed class WebcamConfig
{
    public bool Enabled { get; set; } = false;
    public string DeviceName { get; set; } = "";
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public int Fps { get; set; } = 30;
}

public sealed class VideoConfig
{
    /// <summary>Nom de l'encodeur FFmpeg (h264_nvenc, hevc_amf…) ou « auto ».</summary>
    public string Encoder { get; set; } = "auto";
    public VideoCodec Codec { get; set; } = VideoCodec.H264;
    /// <summary>« native », « 2160 », « 1440 », « 1080 », « 900 », « 720 » ou « custom ».</summary>
    public string Resolution { get; set; } = "native";
    public int CustomWidth { get; set; } = 1920;
    public int CustomHeight { get; set; } = 1080;
    public int Fps { get; set; } = 60;
    public QualityPreset Preset { get; set; } = QualityPreset.Balanced;
    public RateControl RateControl { get; set; } = RateControl.Vbr;
    public int BitrateKbps { get; set; } = 25000;
    /// <summary>Qualité constante (CQ/CQP) : plus bas = meilleure qualité. 18–28 conseillé.</summary>
    public int Quality { get; set; } = 21;
    public int GopSeconds { get; set; } = 1;
    /// <summary>Après la sauvegarde en MKV, créer automatiquement un MP4 (remux sans perte).</summary>
    public bool AutoConvertToMp4 { get; set; } = true;
    public bool KeepMkvAfterConvert { get; set; } = false;
}

public sealed class BufferConfig
{
    public bool Enabled { get; set; } = true;
    public int DurationSeconds { get; set; } = 120;
    public BufferStorage Storage { get; set; } = BufferStorage.Ram;
    public string DiskFolder { get; set; } = "";
    /// <summary>Secondes enregistrées APRÈS l'appui sur le raccourci (0 = aucune).</summary>
    public int SaveAfterSeconds { get; set; } = 0;
    /// <summary>Durée par défaut d'un clip quand le raccourci n'en précise pas (0 = toute la durée du buffer).</summary>
    public int DefaultClipSeconds { get; set; } = 30;
}

public sealed class AudioConfig
{
    public List<AudioSourceConfig> Sources { get; set; } = AudioSourceConfig.Defaults();
    public AudioCodec Codec { get; set; } = AudioCodec.Aac;
    public int BitrateKbps { get; set; } = 192;
    /// <summary>Ajoute en piste 1 un mix de toutes les sources « dans le mix ».</summary>
    public bool MixTrack { get; set; } = true;
}

public sealed class AudioSourceConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public AudioSourceKind Kind { get; set; }
    /// <summary>Identifiant WASAPI du périphérique, ou « default » / « communications ».</summary>
    public string DeviceId { get; set; } = "default";
    /// <summary>Pour Kind = Application : nom(s) d'exécutable séparés par « ; » (ex. « discord.exe »).</summary>
    public string ProcessNames { get; set; } = "";
    /// <summary>
    /// Pour Jeu / Application / Reste du PC : sortie audio à enregistrer. Vide = toutes les sorties, en isolant
    /// l'application (capture par processus). Sinon (« default » ou un identifiant WASAPI) : tout ce qui joue sur cette sortie.
    /// </summary>
    public string OutputDeviceId { get; set; } = "";
    /// <summary>La source enregistre une sortie audio précise (et non une application).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesOutputDevice => Kind is AudioSourceKind.Application or AudioSourceKind.ActiveGame or AudioSourceKind.SystemExceptSelf
        && !string.IsNullOrEmpty(OutputDeviceId);
    public bool Enabled { get; set; } = true;
    public bool InMix { get; set; } = true;
    /// <summary>Gain en dB appliqué à la source (-60 à +36 : certains pilotes virtuels, comme SteelSeries Sonar, rendent un son très faible).</summary>
    public double GainDb { get; set; } = 0;
    public bool Muted { get; set; } = false;
    // Réglages spécifiques au micro
    public bool PushToTalk { get; set; } = false;
    public string PushToTalkKey { get; set; } = "Mouse5";
    public int PushToTalkReleaseMs { get; set; } = 200;
    public bool NoiseSuppression { get; set; } = false;
    public bool NoiseGate { get; set; } = false;
    public double GateThresholdDb { get; set; } = -45;
    public bool Compressor { get; set; } = false;

    /// <summary>Les quatre pistes par défaut, comme SteelSeries Sonar : Game, Chat, Mic, Aux.</summary>
    public static List<AudioSourceConfig> Defaults()
    {
        var list = new List<AudioSourceConfig>
        {
            new() { Id = "jeu", Name = "Game", Kind = AudioSourceKind.ActiveGame },
            new() { Id = "discord", Name = "Chat", Kind = AudioSourceKind.Application, ProcessNames = "discord.exe;discordcanary.exe;discordptb.exe" },
            new() { Id = "micro", Name = "Mic", Kind = AudioSourceKind.InputDevice, DeviceId = "communications", NoiseSuppression = true },
            new() { Id = "systeme", Name = "Aux", Kind = AudioSourceKind.SystemExceptSelf, InMix = false },
        };
        foreach (var s in list) s.ApplySmartAux();
        return list;
    }

    /// <summary>
    /// Piste Aux : le canal « Sonar - Aux » s'il existe (sons distincts du jeu et du chat, donc dans le Mix) ;
    /// sinon tout le PC sauf ZunClip, gardé hors du Mix pour ne pas doubler le son du jeu et du chat.
    /// </summary>
    public void ApplySmartAux()
    {
        if (Kind != AudioSourceKind.SystemExceptSelf || !string.IsNullOrEmpty(OutputDeviceId)) return;
        try
        {
            var aux = Audio.AudioDevices.List(false).FirstOrDefault(d => d.Name.Contains("Sonar - Aux", StringComparison.OrdinalIgnoreCase));
            if (aux != null) { OutputDeviceId = aux.Id; InMix = true; }
        }
        catch { }
    }
}

public sealed class HotkeyBinding
{
    public HotkeyAction Action { get; set; }
    /// <summary>Combinaison : « Alt+F10 », « Ctrl+Shift+S », « Mouse4 », « Pad:Back+RB »…</summary>
    public string Keys { get; set; } = "";
    /// <summary>Pour SaveClip : durée du clip en secondes (0 = durée par défaut).</summary>
    public int Seconds { get; set; } = 0;
    public bool Enabled { get; set; } = true;

    public static List<HotkeyBinding> Defaults() => new()
    {
        new() { Action = HotkeyAction.SaveClip, Keys = "Alt+F10" },
        new() { Action = HotkeyAction.SaveClip, Keys = "Alt+F8", Seconds = 120, Enabled = false },
        new() { Action = HotkeyAction.ToggleRecording, Keys = "Alt+F9" },
        new() { Action = HotkeyAction.Screenshot, Keys = "Alt+F12" },
        new() { Action = HotkeyAction.Marker, Keys = "Alt+F7" },
        new() { Action = HotkeyAction.ToggleMic, Keys = "Alt+F6", Enabled = false },
        new() { Action = HotkeyAction.ToggleBuffer, Keys = "Alt+F11", Enabled = false },
        new() { Action = HotkeyAction.ToggleDesktopCapture, Keys = "Alt+P", Enabled = false },
    };
}

public sealed class LibraryConfig
{
    public string RootFolder { get; set; } = "";
    /// <summary>Modèle de nom : {jeu} {date} {heure} {duree} {type}.</summary>
    public string NamingPattern { get; set; } = "{jeu}_{date}_{heure}";
    public bool FolderPerGame { get; set; } = true;
    /// <summary>Supprimer (vers la corbeille) les clips plus vieux que N jours. 0 = jamais.</summary>
    public int AutoDeleteDays { get; set; } = 0;
    /// <summary>Taille maximale du dossier en Go. 0 = illimité.</summary>
    public double MaxSizeGb { get; set; } = 0;
    public string ScreenshotFormat { get; set; } = "png";
    public int JpegQuality { get; set; } = 92;
    /// <summary>Alerte quand l'espace libre du disque descend sous ce seuil (Go).</summary>
    public double LowDiskWarningGb { get; set; } = 5;
}

public sealed class PrivacyConfig
{
    /// <summary>Fenêtres à masquer : nom d'exe (« 1password.exe ») ou « titre:mot » pour un morceau de titre.</summary>
    public List<string> HiddenWindows { get; set; } = new() { "1password.exe", "bitwarden.exe", "keepass.exe", "keepassxc.exe" };
    public MaskStyle Style { get; set; } = MaskStyle.Blur;
}

public sealed class GamesConfig
{
    public bool AutoDetect { get; set; } = true;
    /// <summary>Télécharge chaque semaine la base des jeux détectables de Discord (des dizaines de milliers de jeux).</summary>
    public bool UseDiscordList { get; set; } = true;
    public bool AutoStartBufferOnGame { get; set; } = false;
    public bool AutoStopBufferOnExit { get; set; } = false;
    public List<GameEntry> CustomGames { get; set; } = new();
    public List<string> Excluded { get; set; } = new();
    public List<GameProfile> Profiles { get; set; } = new();
}

public sealed class GameEntry
{
    public string Exe { get; set; } = "";
    public string Name { get; set; } = "";
}

/// <summary>Réglages propres à un jeu : chaque champ null reprend le réglage général.</summary>
public sealed class GameProfile
{
    public string Exe { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int? Fps { get; set; }
    public string? Resolution { get; set; }
    public int? BitrateKbps { get; set; }
    public VideoCodec? Codec { get; set; }
    public QualityPreset? Preset { get; set; }
    public int? BufferSeconds { get; set; }
    public CaptureMode? CaptureMode { get; set; }
    /// <summary>Sources audio désactivées pour ce jeu (par Id).</summary>
    public List<string> DisabledAudioSources { get; set; } = new();
}

public sealed class NotificationConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>Son de confirmation : désactivé par défaut, car il serait enregistré dans les clips suivants
    /// (la sortie audio de Windows est capturée).</summary>
    public bool Sound { get; set; } = false;
    public bool Popup { get; set; } = true;
    public double SoundVolume { get; set; } = 0.5;
}

public sealed class ApiConfig
{
    /// <summary>Serveur local (127.0.0.1 uniquement) pour Stream Deck / AutoHotkey. Désactivé par défaut.</summary>
    public bool Enabled { get; set; } = false;
    public int Port { get; set; } = 47920;
    public string Token { get; set; } = Guid.NewGuid().ToString("N")[..16];
}

public sealed class UiConfig
{
    public ThemeMode Theme { get; set; } = ThemeMode.Dark;
    public string Accent { get; set; } = "#3DDC97";
    public bool StartWithWindows { get; set; } = false;
    public bool StartMinimized { get; set; } = true;
    public bool FirstRunDone { get; set; } = false;
    public bool CloseToTray { get; set; } = true;
}

public sealed class ShareConfig
{
    /// <summary>Webhook Discord saisi par l'utilisateur. Rien n'est envoyé sans clic explicite.</summary>
    public string DiscordWebhookUrl { get; set; } = "";
}
