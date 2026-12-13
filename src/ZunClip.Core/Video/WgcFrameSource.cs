using System.Runtime.InteropServices;
using ZunClip.Core.Infrastructure;
using Vortice.Direct3D11;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace ZunClip.Core.Video;

/// <summary>
/// Capture via Windows Graphics Capture (API officielle de Windows 10/11).
/// Aucune injection dans le jeu : compatible avec tous les anti-cheats (Vanguard, EAC, BattlEye, FACEIT…).
/// Fonctionne en plein écran « optimisé », sans bordure et fenêtré.
/// </summary>
public sealed unsafe class WgcFrameSource : FrameSource
{
    private readonly IntPtr _hwnd;
    private readonly IntPtr _hmonitor;
    private readonly bool _cursor;
    private readonly bool _wantHdr;
    private readonly int _targetFps;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private Windows.Graphics.SizeInt32 _poolSize;
    private DirectXPixelFormat _format;
    private readonly string _desc;

    private WgcFrameSource(GraphicsDevice gpu, IntPtr hwnd, IntPtr hmonitor, bool cursor, bool hdr, int targetFps, string desc) : base(gpu)
    {
        _hwnd = hwnd; _hmonitor = hmonitor; _cursor = cursor; _wantHdr = hdr; _targetFps = targetFps; _desc = desc;
    }

    public override string Description => _desc;

    public static bool IsSupported
    {
        get { try { return GraphicsCaptureSession.IsSupported(); } catch { return false; } }
    }

    public static WgcFrameSource ForMonitor(GraphicsDevice gpu, DisplayInfo display, bool cursor, int targetFps) =>
        new(gpu, IntPtr.Zero, display.Monitor, cursor, display.IsHdr, targetFps, $"Écran {display.Label}");

    public static WgcFrameSource ForWindow(GraphicsDevice gpu, IntPtr hwnd, bool cursor, bool hdr, int targetFps) =>
        new(gpu, hwnd, IntPtr.Zero, cursor, hdr, targetFps, $"Fenêtre « {Native.GetWindowTitle(hwnd)} »");

    public override void Start()
    {
        _item = _hwnd != IntPtr.Zero ? CreateItemForWindow(_hwnd) : CreateItemForMonitor(_hmonitor);
        _item.Closed += (_, _) => MarkLost("la fenêtre capturée a été fermée");
        _format = _wantHdr ? DirectXPixelFormat.R16G16B16A16Float : DirectXPixelFormat.B8G8R8A8UIntNormalized;
        IsHdr = _wantHdr;
        _poolSize = _item.Size;
        // Pool « free-threaded » : les images arrivent sur un thread système, sans file de messages.
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(Gpu.WinRtDevice, _format, 2, _poolSize);
        _pool.FrameArrived += OnFrameArrived;
        _session = _pool.CreateCaptureSession(_item);
        TrySet(() => _session.IsCursorCaptureEnabled = _cursor, "curseur");
        TrySet(() => _session.IsBorderRequired = false, "bordure jaune");
        // Windows 11 24H2+ : on demande au système de ne pas envoyer plus d'images que nécessaire (économise le GPU à 240 Hz).
        TrySet(() => _session.MinUpdateInterval = TimeSpan.FromTicks(Math.Max(1, HnsClock.PerSecond / Math.Max(1, _targetFps * 2))), "intervalle minimal");
        _session.StartCapture();
        Log.Info($"Capture WGC démarrée : {_desc} ({_poolSize.Width}×{_poolSize.Height}, {(_wantHdr ? "HDR FP16" : "SDR BGRA")})");
    }

    private static void TrySet(Action a, string what)
    {
        try { a(); }
        catch (Exception ex) { Log.Debug($"WGC : réglage « {what} » non pris en charge ({ex.Message})"); }
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        try
        {
            using var frame = sender.TryGetNextFrame();
            if (frame == null) return;
            var size = frame.ContentSize;
            if (size.Width <= 0 || size.Height <= 0) return;
            using (var tex = GetTexture(frame.Surface))
                StoreFrame(tex, size.Width, size.Height);
            if (size.Width != _poolSize.Width || size.Height != _poolSize.Height)
            {
                // Résolution changée (jeu, fenêtre redimensionnée) : on recrée le pool à la bonne taille.
                _poolSize = size;
                sender.Recreate(Gpu.WinRtDevice, _format, 2, size);
                Log.Info($"WGC : nouvelle taille de capture {size.Width}×{size.Height}");
            }
        }
        catch (Exception ex) when ((uint)ex.HResult is 0x887A0005 or 0x887A0007)
        {
            MarkLost("la carte graphique a été réinitialisée (pilote mis à jour ou plantage du GPU)");
        }
        catch (Exception ex)
        {
            Log.Warn("WGC : image ignorée", ex);
        }
    }

    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

    private static ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        IntPtr surfacePtr = MarshalInterface<IDirect3DSurface>.FromManaged(surface);
        try
        {
            var iidAccess = IID_IDirect3DDxgiInterfaceAccess;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(surfacePtr, in iidAccess, out IntPtr access));
            try
            {
                var iid = IID_ID3D11Texture2D;
                IntPtr tex;
                // IDirect3DDxgiInterfaceAccess::GetInterface est la 4e entrée de la vtable (après IUnknown).
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(*(void***)access + 3));
                Marshal.ThrowExceptionForHR(fn(access, &iid, &tex));
                return new ID3D11Texture2D(tex);
            }
            finally { Marshal.Release(access); }
        }
        finally { Marshal.Release(surfacePtr); }
    }

    // ── Création des GraphicsCaptureItem via IGraphicsCaptureItemInterop ──
    private static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid IID_IGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string s, int len, out IntPtr hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr classId, in Guid iid, out IntPtr factory);

    private static IntPtr GetInterop()
    {
        const string cls = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(cls, cls.Length, out IntPtr hs));
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(hs, IID_IGraphicsCaptureItemInterop, out IntPtr f));
            return f;
        }
        finally { WindowsDeleteString(hs); }
    }

    private static GraphicsCaptureItem CreateItem(IntPtr handle, int slot)
    {
        IntPtr interop = GetInterop();
        try
        {
            var iid = IID_IGraphicsCaptureItem;
            IntPtr result;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(*(void***)interop + slot));
            int hr = fn(interop, handle, &iid, &result);
            if (hr < 0)
                throw new UserFacingException(slot == 3
                    ? "Impossible de capturer cette fenêtre (fenêtre protégée, fermée ou d'un autre utilisateur). Essayez la capture de l'écran entier."
                    : "Impossible de capturer cet écran. Vérifiez qu'il est bien branché et actif.", $"HRESULT 0x{hr:X8}");
            try { return GraphicsCaptureItem.FromAbi(result); }
            finally { Marshal.Release(result); }
        }
        finally { Marshal.Release(interop); }
    }

    private static GraphicsCaptureItem CreateItemForWindow(IntPtr hwnd) => CreateItem(hwnd, 3);
    private static GraphicsCaptureItem CreateItemForMonitor(IntPtr hmon) => CreateItem(hmon, 4);

    public override void Dispose()
    {
        try { _session?.Dispose(); } catch { }
        try { if (_pool != null) { _pool.FrameArrived -= OnFrameArrived; _pool.Dispose(); } } catch { }
        _session = null; _pool = null; _item = null;
        base.Dispose();
    }
}
