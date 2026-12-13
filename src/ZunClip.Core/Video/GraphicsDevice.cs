using System.Runtime.InteropServices;
using ZunClip.Core.Infrastructure;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using WinRT;

namespace ZunClip.Core.Video;

/// <summary>
/// Périphérique Direct3D 11 partagé par la capture, la conversion et l'encodeur.
/// Il est créé sur la carte graphique qui possède le meilleur encodeur (NVIDIA en priorité),
/// pour que les images ne quittent jamais la VRAM.
/// </summary>
public sealed class GraphicsDevice : IDisposable
{
    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    public ID3D11VideoDevice VideoDevice { get; }
    public ID3D11VideoContext1 VideoContext { get; }
    public IDXGIAdapter1 Adapter { get; }
    public AdapterInfo Info { get; }
    public Windows.Graphics.DirectX.Direct3D11.IDirect3DDevice WinRtDevice { get; }

    private readonly ID3D11Multithread _mt;

    private GraphicsDevice(IDXGIAdapter1 adapter, AdapterInfo info)
    {
        Adapter = adapter;
        Info = info;
        var levels = new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };
        var flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;
        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, flags, levels, out ID3D11Device device, out ID3D11DeviceContext ctx).CheckError();
        Device = device;
        Context = ctx;
        // Le contexte immédiat est utilisé par plusieurs threads (capture, cadence, encodeur) : protection obligatoire.
        _mt = Device.QueryInterface<ID3D11Multithread>();
        _mt.SetMultithreadProtected(true);
        VideoDevice = Device.QueryInterface<ID3D11VideoDevice>();
        VideoContext = Context.QueryInterface<ID3D11VideoContext1>();
        WinRtDevice = CreateWinRtDevice(Device);
        Log.Info($"Périphérique D3D11 créé sur « {info.Name} » ({info.Vendor}, {info.DedicatedMemoryMb} Mo)");
    }

    /// <summary>Verrou global du contexte D3D11 (pour les séquences d'appels qui doivent rester groupées).</summary>
    public void Enter() => _mt.Enter();
    public void Leave() => _mt.Leave();

    /// <summary>
    /// Crée le périphérique. <paramref name="preferredAdapter"/> : nom (ou partie du nom) de la carte, vide = auto.
    /// Auto = carte matérielle avec le plus de mémoire dédiée, NVIDIA &gt; AMD &gt; Intel à mémoire égale.
    /// </summary>
    public static GraphicsDevice Create(string preferredAdapter = "", int forceAdapterIndex = -1)
    {
        var adapters = Displays.GetAdapters().Where(a => !a.IsSoftware && a.DedicatedMemoryMb > 0).ToList();
        if (adapters.Count == 0)
            throw new UserFacingException("Aucune carte graphique compatible Direct3D 11 n'a été trouvée. Mettez à jour le pilote graphique.");
        AdapterInfo chosen;
        if (forceAdapterIndex >= 0 && adapters.Any(a => a.Index == forceAdapterIndex))
            chosen = adapters.First(a => a.Index == forceAdapterIndex);
        else if (!string.IsNullOrWhiteSpace(preferredAdapter) && adapters.FirstOrDefault(a => a.Name.Contains(preferredAdapter, StringComparison.OrdinalIgnoreCase)) is { } named)
            chosen = named;
        else
            chosen = adapters
                .OrderByDescending(a => a.Vendor == "NVIDIA" ? 3 : a.Vendor == "AMD" ? 2 : a.Vendor == "Intel" ? 1 : 0)
                .ThenByDescending(a => a.DedicatedMemoryMb)
                .First();
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        factory.EnumAdapters1((uint)chosen.Index, out IDXGIAdapter1 adapter).CheckError();
        return new GraphicsDevice(adapter, chosen);
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    private static Windows.Graphics.DirectX.Direct3D11.IDirect3DDevice CreateWinRtDevice(ID3D11Device device)
    {
        using var dxgi = device.QueryInterface<IDXGIDevice>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out IntPtr inspectable));
        try { return MarshalInterface<Windows.Graphics.DirectX.Direct3D11.IDirect3DDevice>.FromAbi(inspectable); }
        finally { Marshal.Release(inspectable); }
    }

    /// <summary>Vrai si le GPU a été réinitialisé (pilote mis à jour, TDR…) : il faut tout recréer.</summary>
    public bool IsLost => Device.DeviceRemovedReason.Failure;

    public void Dispose()
    {
        try { WinRtDevice.Dispose(); } catch { }
        VideoContext.Dispose();
        VideoDevice.Dispose();
        _mt.Dispose();
        Context.ClearState();
        Context.Flush();
        Context.Dispose();
        Device.Dispose();
        Adapter.Dispose();
    }
}
