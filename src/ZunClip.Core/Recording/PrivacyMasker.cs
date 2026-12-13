using ZunClip.Core.Config;
using ZunClip.Core.Infrastructure;

namespace ZunClip.Core.Recording;

/// <summary>
/// Calcule, pour une capture d'écran, les zones à masquer (fenêtres de la liste « vie privée »).
/// On ne masque que la partie réellement visible de chaque fenêtre : une fenêtre cachée derrière
/// le jeu ne fait pas apparaître de rectangle noir sur le jeu.
/// </summary>
public sealed class PrivacyMasker
{
    private readonly Func<PrivacyConfig> _cfg;
    private readonly Dictionary<uint, string> _exeCache = new();
    private long _lastRefresh;
    private List<Native.RECT> _cached = new();

    public PrivacyMasker(Func<PrivacyConfig> cfg) { _cfg = cfg; }

    /// <summary>Zones à masquer, en coordonnées de l'image capturée (origine = coin de l'écran).</summary>
    public IReadOnlyList<Native.RECT> GetMasks(Native.RECT monitorBounds)
    {
        long now = Environment.TickCount64;
        if (now - _lastRefresh < 100) return _cached;   // 10 mises à jour par seconde suffisent
        _lastRefresh = now;
        var rules = _cfg().HiddenWindows;
        if (rules.Count == 0) { _cached = new(); return _cached; }

        var masks = new List<Native.RECT>();
        var above = new List<Native.RECT>();   // fenêtres déjà vues (plus hautes dans l'ordre Z)
        Native.EnumWindows((hwnd, _) =>
        {
            if (!Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd) || Native.IsCloaked(hwnd)) return true;
            var r = Native.GetVisibleBounds(hwnd);
            if (r.Width <= 0 || r.Height <= 0) return true;
            if (Matches(hwnd, rules))
            {
                var visible = new List<Native.RECT> { r };
                foreach (var a in above) visible = Subtract(visible, a);
                foreach (var v in visible)
                {
                    var clipped = Intersect(v, monitorBounds);
                    if (clipped.Width > 0 && clipped.Height > 0)
                        masks.Add(new Native.RECT(clipped.Left - monitorBounds.Left, clipped.Top - monitorBounds.Top,
                                                  clipped.Right - monitorBounds.Left, clipped.Bottom - monitorBounds.Top));
                }
            }
            above.Add(r);
            return masks.Count < Video.FrameConverter.MaxMasks;
        }, IntPtr.Zero);
        _cached = masks;
        return masks;
    }

    private bool Matches(IntPtr hwnd, List<string> rules)
    {
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == Environment.ProcessId) return false;
        if (!_exeCache.TryGetValue(pid, out var exe))
        {
            exe = Path.GetFileName(Native.GetProcessPath(pid) ?? "") ?? "";
            if (_exeCache.Count > 500) _exeCache.Clear();
            _exeCache[pid] = exe;
        }
        string? title = null;
        foreach (var rule in rules)
        {
            if (string.IsNullOrWhiteSpace(rule)) continue;
            if (rule.StartsWith("titre:", StringComparison.OrdinalIgnoreCase))
            {
                title ??= Native.GetWindowTitle(hwnd);
                if (title.Contains(rule[6..].Trim(), StringComparison.OrdinalIgnoreCase)) return true;
            }
            else if (string.Equals(rule.Trim(), exe, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static Native.RECT Intersect(Native.RECT a, Native.RECT b) =>
        new(Math.Max(a.Left, b.Left), Math.Max(a.Top, b.Top), Math.Min(a.Right, b.Right), Math.Min(a.Bottom, b.Bottom));

    /// <summary>Soustrait <paramref name="cut"/> de chaque rectangle (résultat : jusqu'à 4 morceaux par rectangle).</summary>
    public static List<Native.RECT> Subtract(List<Native.RECT> rects, Native.RECT cut)
    {
        var result = new List<Native.RECT>();
        foreach (var r in rects)
        {
            var i = Intersect(r, cut);
            if (i.Width <= 0 || i.Height <= 0) { result.Add(r); continue; }
            if (i.Top > r.Top) result.Add(new(r.Left, r.Top, r.Right, i.Top));
            if (i.Bottom < r.Bottom) result.Add(new(r.Left, i.Bottom, r.Right, r.Bottom));
            if (i.Left > r.Left) result.Add(new(r.Left, i.Top, i.Left, i.Bottom));
            if (i.Right < r.Right) result.Add(new(i.Right, i.Top, r.Right, i.Bottom));
        }
        return result;
    }
}
