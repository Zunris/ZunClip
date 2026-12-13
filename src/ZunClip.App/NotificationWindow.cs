using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Media;
using System.Runtime.InteropServices;
using ZunClip.Core.Infrastructure;

namespace ZunClip.App;

/// <summary>
/// Notification discrète en bas à droite de l'écran : miniature, titre, détail.
/// Ne prend JAMAIS le focus (WS_EX_NOACTIVATE), n'apparaît pas dans la barre des tâches, laisse passer les clics.
/// Au-dessus d'un jeu en plein écran exclusif, Windows ne permet pas d'afficher une fenêtre sans injection :
/// seul le son est alors perceptible (comportement voulu, aucune injection dans le jeu).
/// </summary>
public sealed class NotificationWindow : Form
{
    private const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80, WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000;
    private string _title = "", _detail = "";
    private Image? _thumb;
    private bool _recording;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
    private DateTime _shownAt;
    private const int ShowMs = 3200, FadeMs = 180;
    private static readonly Color Bg = Color.FromArgb(22, 25, 31), Border = Color.FromArgb(44, 48, 56), Text1 = Color.FromArgb(236, 238, 241), Text2 = Color.FromArgb(148, 154, 165);
    private Color _accent = Color.FromArgb(61, 220, 151);
    private readonly PrivateFontCollection _fonts = new();
    private Font _fontTitle, _fontDetail;

    public NotificationWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Bg;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        Opacity = 0;
        var fontPath = Path.Combine(AppPaths.AppDir, "Assets", "fonts", "Geist-Bold.ttf");
        FontFamily family = FontFamily.GenericSansSerif;
        try { if (File.Exists(fontPath)) { _fonts.AddFontFile(fontPath); family = _fonts.Families[0]; } } catch { }
        _fontTitle = new Font(family, 10.5f, FontStyle.Bold);
        _fontDetail = new Font("Segoe UI", 9f, FontStyle.Regular);
        _timer.Tick += (_, _) => Animate();
    }

    protected override bool ShowWithoutActivation => true;

    /// <summary>
    /// La notification n'apparaît jamais dans une capture (ni celle de ZunClip, ni OBS, Discord…) :
    /// Windows l'exclut de toutes les captures d'écran (Windows 10 2004 et plus).
    /// </summary>
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!SetWindowDisplayAffinity(Handle, WDA_EXCLUDEFROMCAPTURE)) SetWindowDisplayAffinity(Handle, WDA_MONITOR);
    }

    private const uint WDA_MONITOR = 0x1, WDA_EXCLUDEFROMCAPTURE = 0x11;
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_LAYERED;
            return cp;
        }
    }

    public void SetAccent(string hex)
    {
        try { _accent = ColorTranslator.FromHtml(hex); } catch { }
    }

    /// <summary>Affiche (ou remplace) la notification. Appelé sur le thread de l'interface.</summary>
    public void ShowNotification(string title, string detail, string? thumbPath, bool recording, bool sound, double volume)
    {
        _title = title; _detail = detail; _recording = recording;
        _thumb?.Dispose(); _thumb = null;
        if (thumbPath != null && File.Exists(thumbPath))
            try { using var fs = File.OpenRead(thumbPath); using var img = Image.FromStream(fs); _thumb = new Bitmap(img, Scale(img.Size, 240)); } catch { }
        float k = DeviceDpi / 96f;
        int w = (int)(340 * k), h = (int)((_thumb != null ? 76 : 60) * k);
        var screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        Bounds = new Rectangle(screen.Right - w - (int)(16 * k), screen.Bottom - h - (int)(16 * k), w, h);
        using (var path = IconTools.Rounded(new RectangleF(0, 0, w, h), 8 * k)) Region = new Region(path);
        _shownAt = DateTime.Now;
        if (!Visible) { Opacity = 0; Show(); }
        Invalidate();
        _timer.Start();
        if (sound) PlaySound(volume);
    }

    private static Size Scale(Size s, int maxW) => s.Width <= maxW ? s : new Size(maxW, Math.Max(1, s.Height * maxW / s.Width));

    private void Animate()
    {
        double t = (DateTime.Now - _shownAt).TotalMilliseconds;
        if (t < FadeMs) Opacity = t / FadeMs * 0.97;
        else if (t < ShowMs) Opacity = 0.97;
        else if (t < ShowMs + FadeMs) Opacity = (1 - (t - ShowMs) / FadeMs) * 0.97;
        else { _timer.Stop(); Hide(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        float k = DeviceDpi / 96f;
        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var path = IconTools.Rounded(r, 8 * k))
        using (var pen = new Pen(Border, 1))
            g.DrawPath(pen, path);
        // Barre d'état à gauche : accent (succès) ou rouge (enregistrement)
        using (var b = new SolidBrush(_recording ? Color.FromArgb(239, 68, 68) : _accent))
            g.FillRectangle(b, 0, 12 * k, 3 * k, Height - 24 * k);
        float x = 16 * k;
        if (_thumb != null)
        {
            float th = Height - 20 * k, tw = th * 16 / 9;
            var dst = new RectangleF(x, 10 * k, tw, th);
            using (var clip = IconTools.Rounded(dst, 4 * k)) { g.SetClip(clip); g.DrawImage(_thumb, dst); g.ResetClip(); }
            x += tw + 12 * k;
        }
        float textW = Width - x - 14 * k;
        var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        bool hasDetail = !string.IsNullOrEmpty(_detail);
        float y = hasDetail ? Height / 2f - 19 * k : Height / 2f - 10 * k;
        using (var b1 = new SolidBrush(Text1)) g.DrawString(_title, _fontTitle, b1, new RectangleF(x, y, textW, 20 * k), fmt);
        if (hasDetail) using (var b2 = new SolidBrush(Text2)) g.DrawString(_detail, _fontDetail, b2, new RectangleF(x, y + 21 * k, textW, 18 * k), fmt);
    }

    // ── Son : un « clic » court et doux, synthétisé (pas de fichier externe) ──
    private static byte[]? _wav;
    private static double _wavVolume = -1;

    private static void PlaySound(double volume)
    {
        try
        {
            if (_wav == null || Math.Abs(_wavVolume - volume) > 0.01) { _wav = BuildChime(volume); _wavVolume = volume; }
            var player = new SoundPlayer(new MemoryStream(_wav));
            player.Play(); // asynchrone, ne bloque pas et ne vole pas le focus
        }
        catch { }
    }

    /// <summary>Deux notes brèves (mi puis la, enveloppe exponentielle) : discret mais reconnaissable.</summary>
    private static byte[] BuildChime(double volume)
    {
        const int rate = 48000;
        int n = rate * 22 / 100;
        var samples = new short[n];
        double amp = Math.Clamp(volume, 0, 1) * 0.35 * short.MaxValue;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)rate;
            double f = t < 0.07 ? 1318.5 : 1760.0;
            double t0 = t < 0.07 ? t : t - 0.07;
            double env = Math.Exp(-t0 * 28) * Math.Min(1, t0 * 400);
            samples[i] = (short)(amp * env * Math.Sin(2 * Math.PI * f * t));
        }
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(n * 2);
        foreach (var s in samples) w.Write(s);
        return ms.ToArray();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); _thumb?.Dispose(); _fontTitle.Dispose(); _fontDetail.Dispose(); _fonts.Dispose(); }
        base.Dispose(disposing);
    }
}
