using Vortice.Direct3D11;
using Vortice.DXGI;

namespace ZunClip.Core.Video;

/// <summary>
/// Source d'images : garde en VRAM une copie de la dernière image capturée.
/// Le thread de cadence vient la lire à la fréquence voulue (60 FPS…), quelle que soit
/// la fréquence de l'écran (144/240 Hz) : les images en trop ne coûtent qu'une copie GPU.
/// </summary>
public abstract class FrameSource : IDisposable
{
    protected readonly GraphicsDevice Gpu;
    protected readonly object TexLock = new();
    private ID3D11Texture2D? _latest;
    private int _latestW, _latestH;
    private long _frameId;
    private long _framesInWindow;
    private long _windowStart = Environment.TickCount64;

    protected FrameSource(GraphicsDevice gpu) { Gpu = gpu; }

    /// <summary>Vrai si les images sont en virgule flottante 16 bits (écran HDR).</summary>
    public bool IsHdr { get; protected set; }
    public bool IsLost { get; protected set; }
    public string? LostReason { get; protected set; }
    /// <summary>Images reçues par seconde (mesure).</summary>
    public double MeasuredFps { get; private set; }
    public abstract string Description { get; }

    public abstract void Start();

    /// <summary>Taille actuelle du contenu capturé (peut changer : fenêtre redimensionnée, changement de résolution).</summary>
    public (int W, int H) ContentSize { get { lock (TexLock) return (_latestW, _latestH); } }

    /// <summary>
    /// Donne accès à la dernière image (sous verrou) : <paramref name="use"/> est appelé avec la texture
    /// et sa taille utile. Retourne faux si aucune image n'a encore été reçue.
    /// </summary>
    public bool UseLatest(Action<ID3D11Texture2D, int, int, long> use)
    {
        lock (TexLock)
        {
            if (_latest == null || _latestW == 0) return false;
            use(_latest, _latestW, _latestH, _frameId);
            return true;
        }
    }

    /// <summary>Copie une image reçue dans la texture « dernière image » (copie GPU, très rapide).</summary>
    protected void StoreFrame(ID3D11Texture2D src, int w, int h)
    {
        lock (TexLock)
        {
            var sd = src.Description;
            w = Math.Min(w, (int)sd.Width);
            h = Math.Min(h, (int)sd.Height);
            if (w <= 0 || h <= 0) return;
            if (_latest == null || _latest.Description.Width < w || _latest.Description.Height < h || _latest.Description.Format != sd.Format
                || _latest.Description.Width > w + 64 || _latest.Description.Height > h + 64)
            {
                _latest?.Dispose();
                _latest = Gpu.Device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = sd.Format,
                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                });
            }
            Gpu.Context.CopySubresourceRegion(_latest, 0, 0, 0, 0, src, 0, new Vortice.Mathematics.Box(0, 0, 0, w, h, 1));
            _latestW = w; _latestH = h;
            _frameId++;
        }
        _framesInWindow++;
        long now = Environment.TickCount64;
        if (now - _windowStart >= 1000)
        {
            MeasuredFps = _framesInWindow * 1000.0 / (now - _windowStart);
            _framesInWindow = 0; _windowStart = now;
        }
    }

    protected void MarkLost(string reason)
    {
        if (IsLost) return;
        IsLost = true;
        LostReason = reason;
        Infrastructure.Log.Warn($"Source de capture perdue : {reason}");
    }

    public virtual void Dispose()
    {
        lock (TexLock) { _latest?.Dispose(); _latest = null; }
        GC.SuppressFinalize(this);
    }
}
