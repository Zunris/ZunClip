namespace ZunClip.Core.Export;

/// <summary>Préréglages d'export fournis avec l'application.</summary>
public static class BuiltInPresets
{
    public static IReadOnlyList<ExportPreset> All { get; } = new List<ExportPreset>
    {
        // Vertical
        new() { Id = "tiktok", Name = "TikTok, Shorts, Reels", Group = "Vertical", Width = 1080, Height = 1920, Fps = 60, Quality = 19, Crop = CropMode.Center, AudioBitrateKbps = 192 },
        // YouTube : le 1440p et le 4K obtiennent un meilleur débit sur YouTube, même depuis une source 1080p.
        new() { Id = "youtube-1080", Name = "YouTube 1080p", Group = "YouTube", Width = 1920, Height = 1080, Quality = 18, AudioBitrateKbps = 256 },
        new() { Id = "youtube-1440", Name = "YouTube 1440p", Group = "YouTube", Width = 2560, Height = 1440, Quality = 18, AudioBitrateKbps = 256 },
        new() { Id = "youtube-4k", Name = "YouTube 4K", Group = "YouTube", Width = 3840, Height = 2160, Quality = 19, AudioBitrateKbps = 256 },
        // Compression à une taille maximale (comme SteelSeries Moments) : résolution, images/s et débit
        // sont calculés automatiquement selon la durée, quelle que soit la longueur de la vidéo.
        new() { Id = "discord-10", Name = "10 Mo (Discord)", Group = "Taille du fichier", TargetSizeMb = 10 },
        new() { Id = "discord-25", Name = "25 Mo", Group = "Taille du fichier", TargetSizeMb = 25 },
        new() { Id = "discord-50", Name = "50 Mo (Discord Nitro Basic)", Group = "Taille du fichier", TargetSizeMb = 50 },
        new() { Id = "taille-100", Name = "100 Mo", Group = "Taille du fichier", TargetSizeMb = 100 },
        new() { Id = "taille-250", Name = "250 Mo", Group = "Taille du fichier", TargetSizeMb = 250 },
        new() { Id = "discord-500", Name = "500 Mo (Discord Nitro)", Group = "Taille du fichier", TargetSizeMb = 500 },
        // Autres réseaux
        new() { Id = "twitter", Name = "X (Twitter)", Group = "Réseaux", Height = 1080, Fps = 60, BitrateKbps = 14000, AudioBitrateKbps = 160 },
        new() { Id = "instagram-1x1", Name = "Instagram carré 1:1", Group = "Réseaux", Width = 1080, Height = 1080, Fps = 30, Quality = 20, Crop = CropMode.Center },
        new() { Id = "instagram-4x5", Name = "Instagram portrait 4:5", Group = "Réseaux", Width = 1080, Height = 1350, Fps = 30, Quality = 20, Crop = CropMode.Center },
        // Fichiers
        new() { Id = "original", Name = "Qualité d'origine (MP4)", Group = "Fichier", Quality = 16, AudioBitrateKbps = 256 },
        new() { Id = "mkv-pistes", Name = "MKV, toutes les pistes audio", Group = "Fichier", Container = "mkv", Quality = 17, AudioTracks = "all", AudioBitrateKbps = 256 },
        new() { Id = "mov", Name = "MOV (montage)", Group = "Fichier", Container = "mov", Quality = 16, AudioTracks = "all", AudioBitrateKbps = 320 },
        new() { Id = "webm", Name = "WebM (VP9)", Group = "Fichier", Container = "webm", Codec = "vp9", Quality = 24, AudioBitrateKbps = 160 },
        new() { Id = "hevc", Name = "HEVC (fichier léger)", Group = "Fichier", Codec = "hevc", Quality = 22 },
        new() { Id = "av1", Name = "AV1 (fichier très léger)", Group = "Fichier", Codec = "av1", Quality = 24 },
        // Images animées
        new() { Id = "gif", Name = "GIF", Group = "Image animée", Codec = "gif", Container = "gif", Width = 480, Fps = 15, AudioTracks = "none" },
        new() { Id = "webp", Name = "WebP animé", Group = "Image animée", Codec = "webp", Container = "webp", Width = 640, Fps = 20, Quality = 25, AudioTracks = "none" },
        // Audio
        new() { Id = "mp3", Name = "MP3 (mix)", Group = "Audio", Codec = "mp3", Container = "mp3", AudioBitrateKbps = 256 },
        new() { Id = "wav", Name = "WAV (mix)", Group = "Audio", Codec = "wav", Container = "wav" },
        new() { Id = "pistes", Name = "Pistes séparées (WAV)", Group = "Audio", Codec = "wav", Container = "wav", AudioTracks = "all" },
    }.Select(p => { p.BuiltIn = true; return p; }).ToList();

    public static ExportPreset? Find(string id, IEnumerable<ExportPreset>? custom = null) =>
        All.FirstOrDefault(p => p.Id == id) ?? custom?.FirstOrDefault(p => p.Id == id);
}
