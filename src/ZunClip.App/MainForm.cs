using System.Runtime.InteropServices;
using System.Text.Json;
using ZunClip.Core.Config;
using ZunClip.Core.Infrastructure;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ZunClip.App;

/// <summary>
/// Fenêtre principale : héberge l'interface (HTML/CSS/JS local, aucun accès Internet) dans WebView2.
/// Barre de titre native Windows, colorée comme l'interface (Windows 11).
/// </summary>
public sealed class MainForm : Form
{
    private readonly AppHost _host;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(14, 16, 20) };
    private Bridge? _bridge;
    private bool _ready;
    private readonly Queue<string> _pending = new();
    public bool ReallyClose { get; set; }

    public MainForm(AppHost host)
    {
        _host = host;
        Text = "ZunClip";
        Icon = new Icon(Path.Combine(AppPaths.AppDir, "Assets", "app.ico"));
        BackColor = Color.FromArgb(14, 16, 20);
        MinimumSize = new Size(1024, 640);
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        LoadBounds();
        Controls.Add(_web);
        _host.UiEvent += (name, data) => Post(new { evt = name, data });
        Load += async (_, _) => await InitWebView();
    }

    private void LoadBounds()
    {
        var st = WindowState_.Load();
        var area = Screen.PrimaryScreen!.WorkingArea;
        var r = st.W > 0 ? new Rectangle(st.X, st.Y, st.W, st.H) : new Rectangle(area.X + area.Width / 2 - 690, area.Y + area.Height / 2 - 420, 1380, 840);
        if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(r))) r = new Rectangle(area.X + 40, area.Y + 40, Math.Min(1380, area.Width - 80), Math.Min(840, area.Height - 80));
        Bounds = r;
        if (st.Maximized) WindowState = FormWindowState.Maximized;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTitleBarColors(_host.Config.Ui.Theme);
        // Recalcule le cadre : la barre de titre Windows est remplacée par celle de l'interface.
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0027 /* NOMOVE|NOSIZE|NOZORDER|FRAMECHANGED */);
    }

    // ── Barre de titre intégrée ──
    // La fenêtre garde son style Windows normal (ancrage, animations, redimensionnement par les bords),
    // mais la zone de la barre de titre est rendue à l'interface. Le déplacement se fait par les zones
    // « app-region: drag » de la page (prises en charge par WebView2).
    private const int WM_NCCALCSIZE = 0x0083;
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
        {
            var before = Marshal.PtrToStructure<RECT>(m.LParam);
            base.WndProc(ref m);                                   // calcul normal (bords + barre de titre)
            var after = Marshal.PtrToStructure<RECT>(m.LParam);
            int top = before.Top;
            if (WindowState == FormWindowState.Maximized)
            {
                // Fenêtre agrandie : Windows la fait déborder de l'épaisseur du cadre, on compense.
                uint dpi = (uint)DeviceDpi;
                top += GetSystemMetricsForDpi(33 /* SM_CYFRAME */, dpi) + GetSystemMetricsForDpi(92 /* SM_CXPADDEDBORDER */, dpi);
            }
            after.Top = top;
            Marshal.StructureToPtr(after, m.LParam, false);
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_ready) Post(new { evt = "fenetre", data = new { maximized = WindowState == FormWindowState.Maximized } });
    }

    /// <summary>Boutons de la barre de titre de l'interface.</summary>
    public void WindowCommand(string cmd)
    {
        switch (cmd)
        {
            case "reduire": WindowState = FormWindowState.Minimized; break;
            case "agrandir": WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; break;
            case "fermer": Close(); break;
        }
    }

    /// <summary>Barre de titre sombre (ou claire) et de la couleur du fond de l'interface.</summary>
    public void ApplyTitleBarColors(ThemeMode theme)
    {
        int dark = theme == ThemeMode.Dark ? 1 : 0;
        DwmSetWindowAttribute(Handle, 20, ref dark, 4);              // DWMWA_USE_IMMERSIVE_DARK_MODE
        int caption = theme == ThemeMode.Dark ? 0x00140E0E : 0x00FAF8F7; // COLORREF 0x00BBGGRR : #0E1014 / #F7F8FA
        DwmSetWindowAttribute(Handle, 35, ref caption, 4);            // DWMWA_CAPTION_COLOR
        int text = theme == ThemeMode.Dark ? 0x00F1EEEC : 0x0019140F;
        DwmSetWindowAttribute(Handle, 36, ref text, 4);               // DWMWA_TEXT_COLOR
        int border = theme == ThemeMode.Dark ? 0x00261F1C : 0x00E3DFDB;
        DwmSetWindowAttribute(Handle, 34, ref border, 4);             // DWMWA_BORDER_COLOR
        BackColor = theme == ThemeMode.Dark ? Color.FromArgb(14, 16, 20) : Color.FromArgb(247, 248, 250);
        _web.DefaultBackgroundColor = BackColor;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private async Task InitWebView()
    {
        try
        {
            var dataDir = Path.Combine(AppPaths.LocalDir, "webview");
            var options = new CoreWebView2EnvironmentOptions("--disable-features=msSmartScreenProtection,msEdgeSidebarV2 --disable-background-networking --no-pings")
            {
                AdditionalBrowserArguments = "--disable-features=msSmartScreenProtection --disable-background-networking --disable-component-update --no-pings",
            };
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir, options);
            await _web.EnsureCoreWebView2Async(env);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(this, "Le composant Microsoft Edge WebView2 est introuvable. Il est inclus dans Windows 11 ; sur Windows 10, installez-le depuis le site de Microsoft puis relancez ZunClip.",
                "ZunClip", MessageBoxButtons.OK, MessageBoxIcon.Error);
            ReallyClose = true; Close();
            return;
        }
        var core = _web.CoreWebView2;
        var s = core.Settings;
        s.AreDevToolsEnabled = Environment.GetEnvironmentVariable("ZUNCLIP_DEVTOOLS") == "1";
        s.AreDefaultContextMenusEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        try { s.IsNonClientRegionSupportEnabled = true; } catch { /* WebView2 trop ancien : la fenêtre se déplace quand même par Alt+Espace */ }
        try { core.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.Strict; } catch { }

        var uiDir = Path.Combine(AppPaths.AppDir, "ui");
        core.SetVirtualHostNameToFolderMapping(Dto.AppHost, uiDir, CoreWebView2HostResourceAccessKind.Deny);
        MapLibrary();
        Directory.CreateDirectory(AppPaths.CacheDir);
        core.SetVirtualHostNameToFolderMapping(Dto.CacheHost, AppPaths.CacheDir, CoreWebView2HostResourceAccessKind.Allow);
        core.AddWebResourceRequestedFilter($"https://{Dto.ExtHost}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnExternalFile;
        // Aucune navigation vers l'extérieur : les liens s'ouvrent dans le navigateur par défaut, seulement sur clic.
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith($"https://{Dto.AppHost}/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.ProcessFailed += (_, e) =>
        {
            Log.Warn($"Interface : processus WebView2 arrêté ({e.ProcessFailedKind}) — rechargement");
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited) return;
            BeginInvoke(() => core.Reload());
        };
        _bridge = new Bridge(_host, this);
        core.WebMessageReceived += (_, e) =>
        {
            string json;
            try { json = e.WebMessageAsJson; } catch { return; }
            _bridge.Handle(json);
        };
        core.Navigate($"https://{Dto.AppHost}/index.html");
        core.NavigationCompleted += (_, _) =>
        {
            _ready = true;
            while (_pending.Count > 0) core.PostWebMessageAsJson(_pending.Dequeue());
        };
    }

    /// <summary>Le dossier de la bibliothèque est servi tel quel (lecture vidéo avec recherche rapide).</summary>
    public void MapLibrary()
    {
        var core = _web.CoreWebView2;
        if (core == null) return;
        try { core.ClearVirtualHostNameToFolderMapping(Dto.ClipsHost); } catch { }
        var root = _host.Config.Library.RootFolder;
        Directory.CreateDirectory(root);
        core.SetVirtualHostNameToFolderMapping(Dto.ClipsHost, root, CoreWebView2HostResourceAccessKind.Allow);
    }

    /// <summary>Fichiers hors du dossier (imports) : servis à la demande, avec prise en charge des plages (recherche dans la vidéo).</summary>
    private void OnExternalFile(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var uri = new Uri(e.Request.Uri);
            var seg = uri.AbsolutePath.Trim('/').Split('/');
            if (seg.Length == 0 || !long.TryParse(seg[0], out long id)) return;
            var item = _host.Library.Get(id);
            if (item == null) return;
            var path = item.Trashed != null ? item.TrashPath ?? item.Path : item.Path;
            if (!item.Playable && item.Proxy != null) path = item.Proxy;
            if (!File.Exists(path)) return;
            var env = _web.CoreWebView2.Environment;
            var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.Asynchronous);
            long len = fs.Length;
            string mime = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".mp4" or ".m4v" => "video/mp4", ".webm" => "video/webm", ".mov" => "video/quicktime", ".mkv" => "video/x-matroska",
                ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", ".gif" => "image/gif", _ => "application/octet-stream",
            };
            string? range = e.Request.Headers.Contains("Range") ? e.Request.Headers.GetHeader("Range") : null;
            if (range != null && range.StartsWith("bytes="))
            {
                var parts = range[6..].Split('-');
                long start = long.Parse(parts[0]);
                long end = parts.Length > 1 && parts[1] != "" ? long.Parse(parts[1]) : Math.Min(len - 1, start + 8 * 1024 * 1024);
                end = Math.Min(end, len - 1);
                fs.Position = start;
                var slice = new SubStream(fs, end - start + 1);
                e.Response = env.CreateWebResourceResponse(slice, 206, "Partial Content",
                    $"Content-Type: {mime}\r\nAccept-Ranges: bytes\r\nContent-Range: bytes {start}-{end}/{len}\r\nContent-Length: {end - start + 1}");
            }
            else
                e.Response = env.CreateWebResourceResponse(fs, 200, "OK", $"Content-Type: {mime}\r\nAccept-Ranges: bytes\r\nContent-Length: {len}");
        }
        catch (Exception ex) { Log.Debug($"Fichier externe : {ex.Message}"); }
    }

    /// <summary>Envoie un message à l'interface (depuis n'importe quel thread).</summary>
    public void Post(object message)
    {
        string json;
        try { json = JsonSerializer.Serialize(message, Bridge.JsonOptions); }
        catch (Exception ex) { Log.Debug($"Sérialisation : {ex.Message}"); return; }
        if (IsDisposed) return;
        try
        {
            BeginInvoke(() =>
            {
                if (!_ready || _web.CoreWebView2 == null) { if (_pending.Count < 200) _pending.Enqueue(json); return; }
                _web.CoreWebView2.PostWebMessageAsJson(json);
            });
        }
        catch (InvalidOperationException) { /* fenêtre pas encore créée */ }
    }

    public void ShowAndActivate()
    {
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
        Post(new { evt = "visible", data = true });
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveBounds();
        if (!ReallyClose && e.CloseReason == CloseReason.UserClosing && _host.Config.Ui.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            Post(new { evt = "visible", data = false });
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) _host.SetMeters(false);
    }

    private void SaveBounds()
    {
        var b = WindowState == FormWindowState.Normal ? Bounds : base.RestoreBounds;
        WindowState_.Save(new WindowState_ { X = b.X, Y = b.Y, W = b.Width, H = b.Height, Maximized = WindowState == FormWindowState.Maximized });
    }

    protected override bool ShowWithoutActivation => AppHost.TestMode;

    /// <summary>Commandes du mode test : « capture chemin.png », « script code-js », « taille L H ».</summary>
    public Task<string> RunTestCommand(string cmd, string arg)
    {
        var tcs = new TaskCompletionSource<string>();
        BeginInvoke(async () =>
        {
            try
            {
                var core = _web.CoreWebView2;
                switch (cmd)
                {
                    case "capture":
                        await using (var fs = File.Create(arg)) await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
                        tcs.SetResult(arg);
                        break;
                    case "script":
                        tcs.SetResult(await core.ExecuteScriptAsync(arg));
                        break;
                    case "taille":
                        var p = arg.Split(' ');
                        Size = new Size(int.Parse(p[0]), int.Parse(p[1]));
                        tcs.SetResult($"fenetre {Width}x{Height}, zone utile {ClientSize.Width}x{ClientSize.Height}, titre « {Text} »");
                        break;
                    default: tcs.SetResult("commande de test inconnue"); break;
                }
            }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    public void SetZoom(double factor) { if (_web.CoreWebView2 != null) _web.ZoomFactor = factor; }

    /// <summary>Position de la fenêtre, mémorisée hors de la configuration (fichier fenetre.json).</summary>
    private sealed class WindowState_
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int W { get; set; }
        public int H { get; set; }
        public bool Maximized { get; set; }
        private static string File_ => Path.Combine(AppPaths.LocalDir, "fenetre.json");
        public static WindowState_ Load() { try { return JsonSerializer.Deserialize<WindowState_>(File.ReadAllText(File_)) ?? new(); } catch { return new(); } }
        public static void Save(WindowState_ s) { try { File.WriteAllText(File_, JsonSerializer.Serialize(s)); } catch { } }
    }
}

/// <summary>Fenêtre de lecture limitée sur un flux (réponse HTTP 206).</summary>
internal sealed class SubStream : Stream
{
    private readonly Stream _inner;
    private long _remaining;
    public SubStream(Stream inner, long length) { _inner = inner; _remaining = length; }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_remaining <= 0) return 0;
        int n = _inner.Read(buffer, offset, (int)Math.Min(count, _remaining));
        _remaining -= n;
        return n;
    }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
}
