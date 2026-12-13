using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ZunClip.App;

/// <summary>Icônes : extraction de l'icône d'un jeu, et icône de la zone de notification selon l'état.</summary>
public static class IconTools
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);

    /// <summary>Enregistre l'icône principale d'un .exe en PNG (64 px si disponible).</summary>
    public static bool ExtractExeIcon(string exePath, string pngPath)
    {
        try
        {
            if (!File.Exists(exePath)) return false;
            var large = new IntPtr[1];
            if (ExtractIconEx(exePath, 0, large, null, 1) > 0 && large[0] != IntPtr.Zero)
            {
                try
                {
                    using var ico = Icon.FromHandle(large[0]);
                    using var bmp = ico.ToBitmap();
                    bmp.Save(pngPath, ImageFormat.Png);
                    return true;
                }
                finally { DestroyIcon(large[0]); }
            }
            using var assoc = Icon.ExtractAssociatedIcon(exePath);
            if (assoc == null) return false;
            using var b = assoc.ToBitmap();
            b.Save(pngPath, ImageFormat.Png);
            return true;
        }
        catch { return false; }
    }

    public enum TrayState { Idle, Buffer, Recording, Error }

    /// <summary>
    /// Icône de la zone de notification : le logo, avec une pastille d'état
    /// (verte = buffer actif, rouge = enregistrement, orange = problème, aucune = arrêté).
    /// </summary>
    public static Icon TrayIcon(TrayState state, int size)
    {
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.Transparent);
            float s = size;
            // Le logo (cookie + caméra), un peu estompé quand le buffer est arrêté
            _logo ??= LoadLogo();
            if (_logo != null)
            {
                using var ia = new ImageAttributes();
                if (state == TrayState.Idle) ia.SetColorMatrix(new ColorMatrix { Matrix33 = 0.55f });
                g.DrawImage(_logo, new Rectangle(0, 0, size, size), 0, 0, _logo.Width, _logo.Height, GraphicsUnit.Pixel, ia);
            }
            // Pastille d'état en bas à droite : verte = buffer actif, rouge = enregistrement, orange = problème
            if (state != TrayState.Idle)
            {
                Color dot = state switch
                {
                    TrayState.Recording => Color.FromArgb(255, 239, 68, 68),
                    TrayState.Error => Color.FromArgb(255, 245, 158, 11),
                    _ => Color.FromArgb(255, 61, 220, 151),
                };
                float r = s * 0.2f, cx = s - r - 0.5f, cy = s - r - 0.5f;
                using var ring = new SolidBrush(Color.FromArgb(255, 14, 16, 20));
                g.FillEllipse(ring, cx - r - 1.2f, cy - r - 1.2f, (r + 1.2f) * 2, (r + 1.2f) * 2);
                using var db = new SolidBrush(dot);
                g.FillEllipse(db, cx - r, cy - r, r * 2, r * 2);
            }
        }
        var h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        DestroyIcon(h);
        return icon;
    }

    private static Image? _logo;
    private static Image? LoadLogo()
    {
        try
        {
            var p = Path.Combine(ZunClip.Core.Infrastructure.AppPaths.AppDir, "Assets", "tray.png");
            return File.Exists(p) ? Image.FromFile(p) : null;
        }
        catch { return null; }
    }

    private static RectangleF Norm(float x, float y, float w, float h) =>
        new(Math.Min(x, x + w), Math.Min(y, y + h), Math.Abs(w), Math.Abs(h));

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
