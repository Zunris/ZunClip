using ZunClip.Core.Infrastructure;
using Vortice.DXGI;

namespace ZunClip.Core.Video;

/// <summary>Carte graphique détectée.</summary>
public sealed record AdapterInfo(int Index, string Name, string Vendor, long DedicatedMemoryMb, long Luid, bool IsSoftware);

/// <summary>Écran détecté (via DXGI + DisplayConfig).</summary>
public sealed record DisplayInfo(
    string DeviceName,        // \\.\DISPLAY1
    string FriendlyName,      // nom commercial (EDID)
    IntPtr Monitor,           // HMONITOR
    Native.RECT Bounds,       // position sur le bureau virtuel
    int RefreshHz,
    bool IsHdr,
    float SdrWhiteNits,
    float MaxLuminanceNits,
    bool IsPrimary,
    int AdapterIndex,
    string AdapterName)
{
    public int Width => Bounds.Width;
    public int Height => Bounds.Height;
    public string Label => $"{(string.IsNullOrEmpty(FriendlyName) ? DeviceName.Replace(@"\\.\", "") : FriendlyName)} — {Width}×{Height} @ {RefreshHz} Hz{(IsHdr ? " HDR" : "")}";
}

public static class Displays
{
    public static string VendorFromId(uint vendorId) => vendorId switch
    {
        0x10DE => "NVIDIA",
        0x1002 or 0x1022 => "AMD",
        0x8086 => "Intel",
        0x1414 => "Microsoft",
        _ => $"0x{vendorId:X4}",
    };

    public static List<AdapterInfo> GetAdapters()
    {
        var list = new List<AdapterInfo>();
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint i = 0; factory.EnumAdapters1(i, out IDXGIAdapter1 adapter).Success; i++)
        {
            using (adapter)
            {
                var d = adapter.Description1;
                bool software = (d.Flags & AdapterFlags.Software) != 0 || d.VendorId == 0x1414;
                list.Add(new AdapterInfo((int)i, d.Description.Trim(), VendorFromId(d.VendorId),
                    (long)(d.DedicatedVideoMemory / (1024 * 1024)), ((long)d.Luid.HighPart << 32) | d.Luid.LowPart, software));
            }
        }
        return list;
    }

    public static List<DisplayInfo> GetDisplays()
    {
        var names = Native.QueryDisplayNames();
        var list = new List<DisplayInfo>();
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out IDXGIAdapter1 adapter).Success; a++)
        {
            using (adapter)
            {
                var adesc = adapter.Description1;
                for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput output).Success; o++)
                {
                    using (output)
                    {
                        var desc = output.Description;
                        if (!desc.AttachedToDesktop) continue;
                        bool hdr = false; float maxLum = 0;
                        try
                        {
                            using var o6 = output.QueryInterface<IDXGIOutput6>();
                            var d1 = o6.Description1;
                            hdr = d1.ColorSpace == ColorSpaceType.RgbFullG2084NoneP2020;
                            maxLum = d1.MaxLuminance;
                        }
                        catch { /* IDXGIOutput6 absent : ancien pilote, pas de HDR */ }
                        var r = desc.DesktopCoordinates;
                        var bounds = new Native.RECT(r.Left, r.Top, r.Right, r.Bottom);
                        names.TryGetValue(desc.DeviceName, out var meta);
                        list.Add(new DisplayInfo(desc.DeviceName, meta.Friendly ?? "", desc.Monitor, bounds,
                            Native.GetRefreshRate(desc.DeviceName), hdr, meta.SdrWhiteNits > 0 ? meta.SdrWhiteNits : 80f,
                            maxLum, bounds.Left == 0 && bounds.Top == 0, (int)a, adesc.Description.Trim()));
                    }
                }
            }
        }
        // Les adaptateurs virtuels (Parsec, etc.) peuvent dupliquer un écran : on garde le premier.
        return list.GroupBy(d => d.DeviceName).Select(g => g.First()).OrderByDescending(d => d.IsPrimary).ThenBy(d => d.Bounds.Left).ToList();
    }

    public static DisplayInfo? Find(string deviceName)
    {
        var all = GetDisplays();
        if (all.Count == 0) return null;
        if (string.IsNullOrEmpty(deviceName)) return all.FirstOrDefault(d => d.IsPrimary) ?? all[0];
        return all.FirstOrDefault(d => string.Equals(d.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(d => d.IsPrimary) ?? all[0];
    }

    public static DisplayInfo? FromMonitorHandle(IntPtr hmon) => GetDisplays().FirstOrDefault(d => d.Monitor == hmon);
}
