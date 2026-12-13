using System.Runtime.InteropServices;
using ZunClip.Core.Infrastructure;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace ZunClip.Core.Video;

/// <summary>
/// Transforme l'image capturée en image prête à encoder, entièrement sur le GPU :
///  1. (si besoin) passe de shader : conversion HDR → SDR (tone mapping) et masquage des fenêtres privées ;
///  2. Video Processor matériel : recadrage, mise à l'échelle et conversion BGRA → NV12 (YUV 4:2:0, BT.709).
/// </summary>
public sealed class FrameConverter : IDisposable
{
    private readonly GraphicsDevice _gpu;
    public int OutWidth { get; }
    public int OutHeight { get; }
    public ID3D11Texture2D Output { get; }

    // Video Processor (recréé si la taille d'entrée change)
    private ID3D11VideoProcessorEnumerator? _vpEnum;
    private ID3D11VideoProcessor? _vp;
    private ID3D11VideoProcessorOutputView? _vpOut;
    private int _vpInW, _vpInH;
    private ID3D11Texture2D? _vpInputTex;
    private ID3D11VideoProcessorInputView? _vpIn;

    // Passe de shader
    private ID3D11VertexShader? _vs;
    private ID3D11PixelShader? _ps;
    private ID3D11SamplerState? _sampler;
    private ID3D11Buffer? _cb;
    private ID3D11Texture2D? _mid;
    private ID3D11RenderTargetView? _midRtv;
    private int _midW, _midH;

    public const int MaxMasks = 16;

    public FrameConverter(GraphicsDevice gpu, int outW, int outH)
    {
        _gpu = gpu;
        OutWidth = outW & ~1;
        OutHeight = outH & ~1;
        Output = gpu.Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)OutWidth, Height = (uint)OutHeight, MipLevels = 1, ArraySize = 1, Format = Format.NV12,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget,
        });
    }

    /// <summary>
    /// Convertit <paramref name="src"/> vers <see cref="Output"/>.
    /// <paramref name="crop"/> : zone de l'image source à garder (null = tout).
    /// <paramref name="masks"/> : rectangles (coordonnées source) à masquer.
    /// </summary>
    public void Convert(ID3D11Texture2D src, int srcW, int srcH, bool srcHdr, float sdrWhiteNits, float maxNits,
                        Native.RECT? crop, IReadOnlyList<Native.RECT> masks, Config.MaskStyle style)
    {
        _gpu.Enter();
        try
        {
            ID3D11Texture2D vpInput = src;
            if (srcHdr || masks.Count > 0)
            {
                RunShaderPass(src, srcW, srcH, srcHdr, sdrWhiteNits, maxNits, masks, style);
                vpInput = _mid!;
            }
            RunVideoProcessor(vpInput, srcW, srcH, crop);
        }
        finally { _gpu.Leave(); }
    }

    /// <summary>
    /// Produit une image BGRA 8 bits (SDR, fenêtres privées masquées) de la taille de la source :
    /// sert aux captures d'écran. La texture renvoyée appartient au convertisseur.
    /// </summary>
    public ID3D11Texture2D RenderSdr(ID3D11Texture2D src, int w, int h, bool srcHdr, float sdrWhiteNits, float maxNits,
                                     IReadOnlyList<Native.RECT> masks, Config.MaskStyle style)
    {
        RunShaderPass(src, w, h, srcHdr, sdrWhiteNits, maxNits, masks, style);
        return _mid!;
    }

    private void RunVideoProcessor(ID3D11Texture2D input, int w, int h, Native.RECT? crop)
    {
        var td = input.Description;
        if (_vp == null || _vpInW != (int)td.Width || _vpInH != (int)td.Height)
        {
            DisposeVp();
            _vpInW = (int)td.Width; _vpInH = (int)td.Height;
            var cd = new VideoProcessorContentDescription
            {
                InputFrameFormat = VideoFrameFormat.Progressive,
                InputWidth = (uint)_vpInW, InputHeight = (uint)_vpInH,
                OutputWidth = (uint)OutWidth, OutputHeight = (uint)OutHeight,
                InputFrameRate = new Rational(60, 1), OutputFrameRate = new Rational(60, 1),
                Usage = VideoUsage.PlaybackNormal,
            };
            _vpEnum = _gpu.VideoDevice.CreateVideoProcessorEnumerator(cd);
            _vp = _gpu.VideoDevice.CreateVideoProcessor(_vpEnum, 0);
            _vpOut = _gpu.VideoDevice.CreateVideoProcessorOutputView(Output, _vpEnum, new VideoProcessorOutputViewDescription
            {
                ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
            });
            var vc = _gpu.VideoContext;
            vc.VideoProcessorSetStreamFrameFormat(_vp, 0, VideoFrameFormat.Progressive);
            vc.VideoProcessorSetStreamAutoProcessingMode(_vp, 0, false);
            vc.VideoProcessorSetStreamColorSpace1(_vp, 0, ColorSpaceType.RgbFullG22NoneP709);
            vc.VideoProcessorSetOutputColorSpace1(_vp, ColorSpaceType.YcbcrStudioG22LeftP709);
        }
        if (_vpIn == null || !ReferenceEquals(_vpInputTex, input))
        {
            _vpIn?.Dispose();
            _vpInputTex = input;
            _vpIn = _gpu.VideoDevice.CreateVideoProcessorInputView(input, _vpEnum!, new VideoProcessorInputViewDescription
            {
                FourCC = 0, ViewDimension = VideoProcessorInputViewDimension.Texture2D,
            });
        }

        // Zone source et rectangle de destination (on garde les proportions, bandes noires si besoin).
        var s = crop ?? new Native.RECT(0, 0, w, h);
        s = new Native.RECT(Math.Clamp(s.Left, 0, w - 1), Math.Clamp(s.Top, 0, h - 1), Math.Clamp(s.Right, 1, w), Math.Clamp(s.Bottom, 1, h));
        double scale = Math.Min(OutWidth / (double)s.Width, OutHeight / (double)s.Height);
        int dw = Math.Min(OutWidth, (int)Math.Round(s.Width * scale));
        int dh = Math.Min(OutHeight, (int)Math.Round(s.Height * scale));
        int dx = (OutWidth - dw) / 2 & ~1, dy = (OutHeight - dh) / 2 & ~1;

        var vc2 = _gpu.VideoContext;
        vc2.VideoProcessorSetStreamSourceRect(_vp!, 0, true, new Vortice.RawRect(s.Left, s.Top, s.Right, s.Bottom));
        vc2.VideoProcessorSetStreamDestRect(_vp!, 0, true, new Vortice.RawRect(dx, dy, dx + dw, dy + dh));
        vc2.VideoProcessorSetOutputTargetRect(_vp!, true, new Vortice.RawRect(0, 0, OutWidth, OutHeight));
        var stream = new VideoProcessorStream { Enable = true, InputSurface = _vpIn };
        vc2.VideoProcessorBlt(_vp!, _vpOut!, 0, 1, new[] { stream }).CheckError();
    }

    // ───────────────────────────── Passe de shader ─────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct ShaderParams
    {
        public float TexW, TexH, WhiteScale, MaxLum;
        public uint Mode, MaskCount, MaskStyle, Pad;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = MaxMasks * 4)] public int[] Masks;
    }

    private const string ShaderSource = @"
Texture2D Src : register(t0);
SamplerState Smp : register(s0);
cbuffer P : register(b0) {
    float2 TexSize; float WhiteScale; float MaxLum;
    uint Mode; uint MaskCount; uint MaskStyle; uint Pad;
    int4 Masks[16];
};
struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
VSOut VS(uint id : SV_VertexID) {
    VSOut o; float2 uv = float2((id << 1) & 2, id & 2);
    o.uv = uv; o.pos = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1); return o;
}
// Tone mapping : on garde intacte la plage SDR (jusqu'à ~80 % du blanc), on compresse doucement les hautes lumières.
float3 ToneMap(float3 c) {
    c = max(c, 0) * WhiteScale;
    float m = max(c.r, max(c.g, c.b));
    const float k = 0.8;
    if (m > k) {
        float range = max(MaxLum - k, 0.01);
        float x = (m - k) / range;
        float y = k + (1.0 - k) * (1.0 - exp(-x * range / (1.0 - k)));
        c *= y / m;
    }
    c = saturate(c);
    // linéaire → sRGB
    return c <= 0.0031308 ? c * 12.92 : 1.055 * pow(c, 1.0 / 2.4) - 0.055;
}
float3 Fetch(float2 uv) {
    float4 c = Src.SampleLevel(Smp, uv, 0);
    return Mode == 1 ? ToneMap(c.rgb) : c.rgb;
}
float4 PS(VSOut i) : SV_Target {
    int2 p = int2(i.pos.xy);
    for (uint m = 0; m < MaskCount; m++) {
        int4 r = Masks[m];
        if (p.x >= r.x && p.y >= r.y && p.x < r.z && p.y < r.w) {
            if (MaskStyle == 0) return float4(0, 0, 0, 1);
            // Flou de type mosaïque douce : moyenne de 9 échantillons au centre d'un bloc de 28 px.
            float2 block = 28.0;
            float2 c0 = (floor(i.pos.xy / block) + 0.5) * block;
            float3 acc = 0;
            [unroll] for (int y = -1; y <= 1; y++) [unroll] for (int x = -1; x <= 1; x++)
                acc += Fetch((c0 + float2(x, y) * block * 0.33) / TexSize);
            return float4(acc / 9.0, 1);
        }
    }
    return float4(Fetch(i.uv), 1);
}";

    private void EnsureShaders()
    {
        if (_ps != null) return;
        var vsBlob = Compiler.Compile(ShaderSource, "VS", "convert.hlsl", "vs_5_0");
        var psBlob = Compiler.Compile(ShaderSource, "PS", "convert.hlsl", "ps_5_0");
        _vs = _gpu.Device.CreateVertexShader(vsBlob.Span);
        _ps = _gpu.Device.CreatePixelShader(psBlob.Span);
        _sampler = _gpu.Device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Clamp));
        _cb = _gpu.Device.CreateBuffer(new BufferDescription((uint)(32 + MaxMasks * 16), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));
    }

    private unsafe void RunShaderPass(ID3D11Texture2D src, int w, int h, bool hdr, float sdrWhiteNits, float maxNits,
                                      IReadOnlyList<Native.RECT> masks, Config.MaskStyle style)
    {
        EnsureShaders();
        var sd = src.Description;
        if (_mid == null || _midW != (int)sd.Width || _midH != (int)sd.Height)
        {
            _midRtv?.Dispose(); _mid?.Dispose();
            _midW = (int)sd.Width; _midH = (int)sd.Height;
            _mid = _gpu.Device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)_midW, Height = (uint)_midH, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            });
            _midRtv = _gpu.Device.CreateRenderTargetView(_mid);
        }

        // Paramètres du shader
        var mapped = _gpu.Context.Map(_cb!, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        var f = (float*)mapped.DataPointer;
        f[0] = sd.Width; f[1] = sd.Height;
        f[2] = 80f / Math.Max(80f, sdrWhiteNits);                 // scRGB : 1,0 = 80 nits
        f[3] = Math.Max(1.2f, (maxNits > 0 ? maxNits : 1000f) / Math.Max(80f, sdrWhiteNits));
        var u = (uint*)(f + 4);
        int count = Math.Min(masks.Count, MaxMasks);
        u[0] = hdr ? 1u : 0u; u[1] = (uint)count; u[2] = style == Config.MaskStyle.Black ? 0u : 1u; u[3] = 0;
        var m = (int*)(f + 8);
        for (int i = 0; i < count; i++)
        {
            m[i * 4 + 0] = masks[i].Left; m[i * 4 + 1] = masks[i].Top; m[i * 4 + 2] = masks[i].Right; m[i * 4 + 3] = masks[i].Bottom;
        }
        _gpu.Context.Unmap(_cb!, 0);

        using var srv = _gpu.Device.CreateShaderResourceView(src);
        var ctx = _gpu.Context;
        ctx.OMSetRenderTargets(_midRtv!);
        ctx.RSSetViewport(new Viewport(0, 0, sd.Width, sd.Height));
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.IASetInputLayout(null);
        ctx.VSSetShader(_vs);
        ctx.PSSetShader(_ps);
        ctx.PSSetShaderResource(0, srv);
        ctx.PSSetSampler(0, _sampler);
        ctx.PSSetConstantBuffer(0, _cb);
        ctx.Draw(3, 0);
        ctx.PSSetShaderResource(0, null!);
        ctx.OMSetRenderTargets((ID3D11RenderTargetView)null!);
    }

    private void DisposeVp()
    {
        _vpIn?.Dispose(); _vpIn = null; _vpInputTex = null;
        _vpOut?.Dispose(); _vpOut = null;
        _vp?.Dispose(); _vp = null;
        _vpEnum?.Dispose(); _vpEnum = null;
    }

    public void Dispose()
    {
        DisposeVp();
        _midRtv?.Dispose(); _mid?.Dispose();
        _vs?.Dispose(); _ps?.Dispose(); _sampler?.Dispose(); _cb?.Dispose();
        Output.Dispose();
    }
}
