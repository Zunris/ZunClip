using System.Text.Json.Serialization;

namespace ZunClip.Core.Export;

/// <summary>
/// Projet de montage NON destructif : le fichier d'origine n'est jamais modifié.
/// Tous les temps sont en secondes. Les temps des effets (texte, zoom, flou…) sont exprimés sur la
/// ligne de temps du montage (après découpe et changements de vitesse) ; ceux des segments sur la source.
/// Enregistré en JSON dans « projets » (sauvegarde automatique par l'éditeur).
/// </summary>
public sealed class EditProject
{
    public int Version { get; set; } = 1;
    public long MediaId { get; set; }
    public string Name { get; set; } = "";
    public DateTime Modified { get; set; } = DateTime.Now;

    /// <summary>Morceaux gardés, dans l'ordre du montage (fusion de plusieurs clips possible).</summary>
    public List<Segment> Segments { get; set; } = new();
    /// <summary>Réglage de chaque piste audio des sources (même index que dans le fichier).</summary>
    public List<TrackMix> Tracks { get; set; } = new();
    public double AudioFadeIn { get; set; }
    public double AudioFadeOut { get; set; }
    public double VideoFadeIn { get; set; }
    public double VideoFadeOut { get; set; }
    public MusicTrack? Music { get; set; }
    public List<TextOverlay> Texts { get; set; } = new();
    public List<BlurZone> Blurs { get; set; } = new();
    public List<ZoomKey> Zooms { get; set; } = new();
    public WebcamOverlay? Webcam { get; set; }
    public List<Caption> Captions { get; set; } = new();
    public CaptionStyle CaptionStyle { get; set; } = new();
    /// <summary>Réglages du recadrage vertical (TikTok / Shorts / Reels).</summary>
    public VerticalSettings Vertical { get; set; } = new();

    [JsonIgnore] public double Duration => Segments.Sum(s => s.TimelineDuration);
}

public sealed class Segment
{
    public string Source { get; set; } = "";
    public long MediaId { get; set; }
    public double In { get; set; }
    public double Out { get; set; }
    /// <summary>Vitesse au début du segment (1 = normale, 0.25 à 4).</summary>
    public double Speed { get; set; } = 1;
    /// <summary>Vitesse à la fin (rampe de vitesse) ; null = constante.</summary>
    public double? SpeedEnd { get; set; }

    [JsonIgnore] public double SourceDuration => Math.Max(0, Out - In);
    /// <summary>Durée sur la ligne de temps : intégrale de 1/vitesse (rampe linéaire de la vitesse).</summary>
    [JsonIgnore]
    public double TimelineDuration
    {
        get
        {
            double a = Clamp(Speed), b = Clamp(SpeedEnd ?? Speed);
            if (Math.Abs(a - b) < 1e-6) return SourceDuration / a;
            // vitesse linéaire en fonction du temps source : ∫ ds / v(s) = D * ln(b/a) / (b - a)
            return SourceDuration * Math.Log(b / a) / (b - a);
        }
    }
    public static double Clamp(double s) => Math.Clamp(s, 0.1, 8);
}

public sealed class TrackMix
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Volume linéaire (0 à 3).</summary>
    public double Volume { get; set; } = 1;
    /// <summary>Courbe de volume optionnelle (temps de la ligne de temps → volume).</summary>
    public List<KeyValue> Curve { get; set; } = new();
}

public sealed class KeyValue
{
    public double Time { get; set; }
    public double Value { get; set; }
    public KeyValue() { }
    public KeyValue(double t, double v) { Time = t; Value = v; }
}

public sealed class MusicTrack
{
    public string Path { get; set; } = "";
    /// <summary>Début sur la ligne de temps.</summary>
    public double Start { get; set; }
    /// <summary>Décalage dans le fichier musical.</summary>
    public double Offset { get; set; }
    public double Volume { get; set; } = 0.5;
    public double FadeIn { get; set; } = 1;
    public double FadeOut { get; set; } = 2;
}

public sealed class TextOverlay
{
    public string Text { get; set; } = "";
    public double Start { get; set; }
    public double End { get; set; }
    /// <summary>Centre du texte, relatif (0–1).</summary>
    public double X { get; set; } = 0.5;
    public double Y { get; set; } = 0.15;
    /// <summary>Hauteur des lettres relative à la hauteur de l'image.</summary>
    public double Size { get; set; } = 0.07;
    public string Color { get; set; } = "#FFFFFF";
    /// <summary>contour | boite | simple</summary>
    public string Style { get; set; } = "contour";
}

public sealed class BlurZone
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; } = 0.2;
    public double H { get; set; } = 0.1;
    public double Start { get; set; }
    public double End { get; set; }
}

/// <summary>Image clé de zoom : rectangle visible (relatif) à un instant. Entre deux clés : transition adoucie.</summary>
public sealed class ZoomKey
{
    public double Time { get; set; }
    /// <summary>Facteur de zoom (1 = plein cadre, 2 = moitié).</summary>
    public double Zoom { get; set; } = 1;
    /// <summary>Centre de la zone visible (0–1).</summary>
    public double CenterX { get; set; } = 0.5;
    public double CenterY { get; set; } = 0.5;
}

public sealed class WebcamOverlay
{
    /// <summary>Zone de la webcam dans l'image source (si elle est incrustée dans la capture), relative.</summary>
    public Rect Source { get; set; } = new();
    /// <summary>Position de l'incrustation dans l'image finale, relative.</summary>
    public Rect Dest { get; set; } = new() { X = 0.72, Y = 0.04, W = 0.25, H = 0.25 };
    /// <summary>Index du flux vidéo webcam séparé dans le fichier (1 = 2e flux vidéo), ou -1 pour une zone de l'image.</summary>
    public int StreamIndex { get; set; } = -1;
}

public sealed class Rect
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; } = 1;
    public double H { get; set; } = 1;
}

public sealed class Caption
{
    public double Start { get; set; }
    public double End { get; set; }
    public string Text { get; set; } = "";
    /// <summary>Mots horodatés (pour la mise en évidence mot à mot façon TikTok).</summary>
    public List<CaptionWord> Words { get; set; } = new();
}

public sealed class CaptionWord
{
    public double Start { get; set; }
    public double End { get; set; }
    public string Text { get; set; } = "";
}

public sealed class CaptionStyle
{
    public string Color { get; set; } = "#FFFFFF";
    public string Highlight { get; set; } = "#3DDC97";
    /// <summary>Position verticale du centre (0–1).</summary>
    public double Y { get; set; } = 0.72;
    public double Size { get; set; } = 0.065;
    public bool Uppercase { get; set; } = true;
    public bool WordByWord { get; set; } = true;
}

public sealed class VerticalSettings
{
    public CropMode Mode { get; set; } = CropMode.Center;
    /// <summary>Cadre fixe : position horizontale du cadre (0 = tout à gauche, 0,5 = centre, 1 = tout à droite).</summary>
    public double Position { get; set; } = 0.5;
    /// <summary>Position horizontale du cadre recadré (0 = gauche, 1 = droite) au fil du temps.</summary>
    public List<KeyValue> CropX { get; set; } = new();
    /// <summary>Zone de la webcam dans la source (mode « webcam en haut »).</summary>
    public Rect WebcamRect { get; set; } = new() { X = 0.75, Y = 0.0, W = 0.25, H = 0.25 };
    /// <summary>Part de la hauteur occupée par la webcam (mode « webcam en haut »).</summary>
    public double WebcamShare { get; set; } = 0.38;
}
