namespace ZunClip.Core.Library;

/// <summary>Un élément de la bibliothèque : clip, enregistrement, capture d'écran, export ou fichier importé.</summary>
public sealed class MediaItem
{
    public long Id { get; set; }
    public string Path { get; set; } = "";
    /// <summary>« clip », « enregistrement », « capture », « export » ou « import ».</summary>
    public string Kind { get; set; } = "clip";
    public string Title { get; set; } = "";
    public string Game { get; set; } = "";
    public string GameExe { get; set; } = "";
    public DateTime Created { get; set; }
    public double Duration { get; set; }
    public long Size { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public string VideoCodec { get; set; } = "";
    public List<string> AudioTracks { get; set; } = new();
    public bool Favorite { get; set; }
    public List<string> Tags { get; set; } = new();
    public string Note { get; set; } = "";
    public List<double> Markers { get; set; } = new();
    public DateTime? Trashed { get; set; }
    public string? TrashPath { get; set; }
    public string? Thumb { get; set; }
    public bool Probed { get; set; }
    /// <summary>Le fichier peut-il être lu directement par le lecteur intégré (MP4/WebM en H.264/AV1/VP9) ?</summary>
    public bool Playable { get; set; }
    public string? Proxy { get; set; }

    public bool IsImage => Kind == "capture";
    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>Filtre et tri de la vue bibliothèque.</summary>
public sealed class LibraryQuery
{
    public string? Search { get; set; }
    public string? Game { get; set; }
    public string? Kind { get; set; }
    public bool FavoritesOnly { get; set; }
    public bool Trash { get; set; }
    public string? Tag { get; set; }
    /// <summary>date | duree | taille | jeu | nom</summary>
    public string Sort { get; set; } = "date";
    public bool Descending { get; set; } = true;
}

public sealed record GameUsage(string Game, string GameExe, int Count, long Bytes, string? Icon);

public sealed record LibraryUsage(long TotalBytes, long TrashBytes, int Count, int TrashCount, IReadOnlyList<GameUsage> Games, long DiskFreeBytes, long DiskTotalBytes);
