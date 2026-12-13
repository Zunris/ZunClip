using System.Globalization;
using System.Text;

namespace ZunClip.Core.Export;

/// <summary>
/// Sous-titres « façon TikTok » : gros texte centré, contour épais, mot en cours mis en couleur.
/// Produits au format ASS (rendu par libass dans FFmpeg, police Geist fournie avec l'application).
/// </summary>
public static class Captions
{
    public static string BuildAss(EditProject p, ExportPreset preset, int srcW, int srcH)
    {
        var (w, h) = ExportPlanner.OutputSize(preset, srcW, srcH);
        var st = p.CaptionStyle;
        int size = Math.Max(16, (int)(st.Size * Math.Min(w, h)));
        int outline = Math.Max(2, size / 9);
        var sb = new StringBuilder();
        sb.AppendLine("[Script Info]");
        sb.AppendLine("ScriptType: v4.00+");
        sb.AppendLine($"PlayResX: {w}");
        sb.AppendLine($"PlayResY: {h}");
        sb.AppendLine("WrapStyle: 0");
        sb.AppendLine("ScaledBorderAndShadow: yes");
        sb.AppendLine();
        sb.AppendLine("[V4+ Styles]");
        sb.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
        sb.AppendLine($"Style: Clip,Geist,{size},{AssColor(st.Color)},{AssColor(st.Highlight)},&H00000000,&H64000000,-1,0,0,0,100,100,0,0,1,{outline},0,5,{w / 12},{w / 12},0,1");
        sb.AppendLine();
        sb.AppendLine("[Events]");
        sb.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");
        int x = w / 2, y = (int)(h * Math.Clamp(st.Y, 0.05, 0.95));
        foreach (var c in p.Captions.OrderBy(c => c.Start))
        {
            if (string.IsNullOrWhiteSpace(c.Text) || c.End <= c.Start) continue;
            string Fix(string s) => Escape(st.Uppercase ? s.ToUpper(CultureInfo.CurrentCulture) : s);
            if (st.WordByWord && c.Words.Count > 1)
            {
                for (int i = 0; i < c.Words.Count; i++)
                {
                    var word = c.Words[i];
                    double start = i == 0 ? c.Start : word.Start;
                    double end = i == c.Words.Count - 1 ? c.End : c.Words[i + 1].Start;
                    if (end <= start) continue;
                    var line = new StringBuilder();
                    for (int j = 0; j < c.Words.Count; j++)
                    {
                        if (j > 0) line.Append(' ');
                        line.Append(j == i ? $"{{\\c{AssColor(st.Highlight)}}}{Fix(c.Words[j].Text)}{{\\c{AssColor(st.Color)}}}" : Fix(c.Words[j].Text));
                    }
                    sb.AppendLine($"Dialogue: 0,{T(start)},{T(end)},Clip,,0,0,0,,{{\\pos({x},{y})}}{line}");
                }
            }
            else sb.AppendLine($"Dialogue: 0,{T(c.Start)},{T(c.End)},Clip,,0,0,0,,{{\\pos({x},{y})}}{Fix(c.Text)}");
        }
        return sb.ToString();
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("{", "(").Replace("}", ")").Replace("\r", "").Replace("\n", "\\N");

    /// <summary>#RRGGBB → &amp;H00BBGGRR (format ASS).</summary>
    public static string AssColor(string hex)
    {
        hex = hex.Trim().TrimStart('#');
        if (hex.Length != 6 || !hex.All(Uri.IsHexDigit)) hex = "FFFFFF";
        return $"&H00{hex[4..6]}{hex[2..4]}{hex[0..2]}".ToUpperInvariant();
    }

    private static string T(double s)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, s));
        return $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds / 10:00}";
    }
}
