using ZunClip.Core.Config;
using ZunClip.Core.Infrastructure;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ZunClip.Core.Recording;

/// <summary>Capture d'écran PNG/JPG à partir de la dernière image capturée (HDR converti en SDR, fenêtres privées masquées).</summary>
public static class Screenshot
{
    public static async Task SaveAsync(CaptureSession s, string path, int jpegQuality, PrivacyConfig privacy)
    {
        byte[]? pixels = null;
        int width = 0, height = 0;
        var masks = s.Plan.Window == IntPtr.Zero && privacy.HiddenWindows.Count > 0
            ? new PrivacyMasker(() => privacy).GetMasks(s.Plan.Display.Bounds) : (IReadOnlyList<Native.RECT>)Array.Empty<Native.RECT>();
        bool ok = s.Source.UseLatest((tex, w, h, _) =>
        {
            s.Gpu.Enter();
            try
            {
                var sdr = s.Converter.RenderSdr(tex, w, h, s.Source.IsHdr, s.Plan.Display.SdrWhiteNits, s.Plan.Display.MaxLuminanceNits, masks, privacy.Style);
                var crop = s.Plan.Crop ?? new Native.RECT(0, 0, w, h);
                width = Math.Min(crop.Width, w - crop.Left); height = Math.Min(crop.Height, h - crop.Top);
                using var staging = s.Gpu.Device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read,
                });
                s.Gpu.Context.CopySubresourceRegion(staging, 0, 0, 0, 0, sdr, 0, new Vortice.Mathematics.Box(crop.Left, crop.Top, 0, crop.Left + width, crop.Top + height, 1));
                var map = s.Gpu.Context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                try
                {
                    pixels = new byte[width * height * 4];
                    unsafe
                    {
                        for (int y = 0; y < height; y++)
                            new ReadOnlySpan<byte>((byte*)map.DataPointer + y * map.RowPitch, width * 4).CopyTo(pixels.AsSpan(y * width * 4));
                    }
                }
                finally { s.Gpu.Context.Unmap(staging, 0); }
            }
            finally { s.Gpu.Leave(); }
        });
        if (!ok || pixels == null) throw new UserFacingException("Aucune image n'a encore été capturée : réessayez dans une seconde.");
        // Opaque : on force l'alpha à 255 (certaines fenêtres renvoient un alpha nul)
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

        bool jpg = path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase);
        using var mem = new InMemoryRandomAccessStream();
        BitmapEncoder encoder;
        if (jpg)
        {
            var props = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(Math.Clamp(jpegQuality, 10, 100) / 100f, Windows.Foundation.PropertyType.Single) };
            encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, mem, props);
        }
        else encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, mem);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        mem.Seek(0);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var file = File.Create(path);
        await mem.AsStreamForRead().CopyToAsync(file);
    }
}
