using ZunClip.Core.Infrastructure;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace ZunClip.Core.Video;

/// <summary>
/// Capture d'un écran via DXGI Desktop Duplication (solution de secours si WGC échoue).
/// Toujours sans injection. Le curseur n'est pas incrusté dans ce mode.
/// </summary>
public sealed class DxgiFrameSource : FrameSource
{
    private readonly DisplayInfo _display;
    private Thread? _thread;
    private volatile bool _stop;
    private IDXGIOutputDuplication? _dup;

    public DxgiFrameSource(GraphicsDevice gpu, DisplayInfo display) : base(gpu) { _display = display; }

    public override string Description => $"Écran {_display.Label} (DXGI)";

    public override void Start()
    {
        CreateDuplication();
        _thread = new Thread(Loop) { IsBackground = true, Name = "CaptureDXGI", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void CreateDuplication()
    {
        _dup?.Dispose(); _dup = null;
        // La duplication exige que le périphérique soit sur la carte qui affiche l'écran.
        for (uint o = 0; Gpu.Adapter.EnumOutputs(o, out IDXGIOutput output).Success; o++)
        {
            using (output)
            {
                if (!string.Equals(output.Description.DeviceName, _display.DeviceName, StringComparison.OrdinalIgnoreCase)) continue;
                if (_display.IsHdr)
                {
                    using var o5 = output.QueryInterface<IDXGIOutput5>();
                    _dup = o5.DuplicateOutput1(Gpu.Device, 0, new[] { Format.R16G16B16A16_Float, Format.B8G8R8A8_UNorm });
                }
                else
                {
                    using var o1 = output.QueryInterface<IDXGIOutput1>();
                    _dup = o1.DuplicateOutput(Gpu.Device);
                }
                IsHdr = _dup.Description.ModeDescription.Format == Format.R16G16B16A16_Float;
                Log.Info($"Capture DXGI démarrée sur {_display.Label}");
                return;
            }
        }
        throw new UserFacingException("La capture DXGI de cet écran est impossible : il n'est pas relié à la carte graphique utilisée pour l'encodage. Utilisez le mode de capture « Automatique ».");
    }

    private void Loop()
    {
        Native.EnterMmcss("Capture");
        while (!_stop)
        {
            try
            {
                if (_dup == null) { Thread.Sleep(250); CreateDuplication(); continue; }
                var r = _dup.AcquireNextFrame(100, out OutduplFrameInfo info, out IDXGIResource? res);
                if (r.Code == unchecked((int)0x887A0027)) continue; // DXGI_ERROR_WAIT_TIMEOUT : écran inchangé
                if (r.Code == unchecked((int)0x887A0026))           // DXGI_ERROR_ACCESS_LOST : changement de mode, UAC…
                {
                    Log.Info("DXGI : accès perdu (changement de résolution, écran sécurisé), reprise…");
                    _dup.Dispose(); _dup = null;
                    continue;
                }
                r.CheckError();
                try
                {
                    if (info.LastPresentTime != 0 && res != null)
                    {
                        using var tex = res.QueryInterface<ID3D11Texture2D>();
                        var d = tex.Description;
                        StoreFrame(tex, (int)d.Width, (int)d.Height);
                    }
                }
                finally
                {
                    res?.Dispose();
                    _dup.ReleaseFrame();
                }
            }
            catch (Exception ex) when ((uint)ex.HResult is 0x887A0005 or 0x887A0007)
            {
                MarkLost("la carte graphique a été réinitialisée");
                return;
            }
            catch (Exception ex)
            {
                Log.Warn("DXGI : erreur de capture, nouvel essai", ex);
                try { _dup?.Dispose(); } catch { }
                _dup = null;
                Thread.Sleep(500);
            }
        }
    }

    public override void Dispose()
    {
        _stop = true;
        _thread?.Join(1000);
        _dup?.Dispose();
        base.Dispose();
    }
}
