namespace ZunClip.Core.Export;

public enum CropMode { None, Center, Manual, BlurBackground, WebcamTop }

/// <summary>Préréglage d'export (intégré ou créé par l'utilisateur).</summary>
public sealed class ExportPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Group { get; set; } = "Perso";
    public bool BuiltIn { get; set; }
    /// <summary>0 = taille de la source.</summary>
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>0 = FPS de la source.</summary>
    public int Fps { get; set; }
    /// <summary>h264, hevc, av1, vp9, gif, webp, mp3, wav, flac, aac.</summary>
    public string Codec { get; set; } = "h264";
    /// <summary>mp4, mkv, mov, webm, gif, webp, mp3, wav, m4a, flac.</summary>
    public string Container { get; set; } = "mp4";
    /// <summary>Débit vidéo (kb/s) ; 0 = qualité constante (<see cref="Quality"/>).</summary>
    public int BitrateKbps { get; set; }
    public int Quality { get; set; } = 20;
    /// <summary>Taille maximale du fichier en Mo (Discord) ; 0 = pas de limite.</summary>
    public double TargetSizeMb { get; set; }
    public CropMode Crop { get; set; } = CropMode.None;
    /// <summary>« mix » (une piste mixée selon l'éditeur), « all » (toutes les pistes séparées), « none ».</summary>
    public string AudioTracks { get; set; } = "mix";
    public int AudioBitrateKbps { get; set; } = 192;
    public bool UseHardware { get; set; } = true;
}
