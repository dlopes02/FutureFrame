using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace FutureFrame.Rendering;

/// <summary>
/// GPU resources and dispatch logic for NVIDIA Image Scaling 1.0.3 (NVScaler compute shader).
/// Constants are computed exactly like NVScalerUpdateConfig() in NIS_Config.h.
/// </summary>
internal sealed class NisResources : IDisposable
{
    // Layout must match the cbuffer in Nis.hlsl (NISConfig is 256-byte aligned in the SDK).
    [StructLayout(LayoutKind.Sequential)]
    private struct Config
    {
        public float kDetectRatio, kDetectThres, kMinContrastRatio, kRatioNorm;
        public float kContrastBoost, kEps, kSharpStartY, kSharpScaleY;
        public float kSharpStrengthMin, kSharpStrengthScale, kSharpLimitMin, kSharpLimitScale;
        public float kScaleX, kScaleY, kDstNormX, kDstNormY;
        public float kSrcNormX, kSrcNormY;
        public uint kInputViewportOriginX, kInputViewportOriginY, kInputViewportWidth, kInputViewportHeight;
        public uint kOutputViewportOriginX, kOutputViewportOriginY, kOutputViewportWidth, kOutputViewportHeight;
        public float reserved0, reserved1;
    }

    private const int BlockWidth = 32;
    private const int BlockHeight = 24;

    private readonly GpuContext _gpu;
    private readonly ID3D11Texture2D _coefScaleTex;
    private readonly ID3D11Texture2D _coefUsmTex;
    private readonly ID3D11ShaderResourceView _coefScale;
    private readonly ID3D11ShaderResourceView _coefUsm;
    private readonly ID3D11Buffer _cb;

    private ID3D11Texture2D? _outTex;
    private ID3D11UnorderedAccessView? _outUav;
    private ID3D11ShaderResourceView? _outSrv;
    private int _outW, _outH;

    public NisResources(GpuContext gpu)
    {
        _gpu = gpu;
        (_coefScaleTex, _coefScale) = CreateCoefTexture(NisCoefficients.Scale);
        (_coefUsmTex, _coefUsm) = CreateCoefTexture(NisCoefficients.Usm);
        _cb = gpu.Device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<Config>(), BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic, CpuAccessFlags.Write));
    }

    /// <summary>NIS supports upscale factors between 1x and 2x on each axis.</summary>
    public static bool IsScaleSupported(int srcW, int srcH, int dstW, int dstH)
    {
        if (srcW <= 0 || srcH <= 0 || dstW <= 0 || dstH <= 0) return false;
        float sx = srcW / (float)dstW, sy = srcH / (float)dstH;
        return sx >= 0.5f && sx <= 1f && sy >= 0.5f && sy <= 1f;
    }

    private unsafe (ID3D11Texture2D, ID3D11ShaderResourceView) CreateCoefTexture(float[] data)
    {
        // 2 texels (float4 each) wide, 64 phases tall.
        var desc = new Texture2DDescription
        {
            Width = NisCoefficients.FilterSize / 4,
            Height = NisCoefficients.PhaseCount,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R32G32B32A32_Float,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Immutable,
            BindFlags = BindFlags.ShaderResource,
        };
        fixed (float* p = data)
        {
            var tex = _gpu.Device.CreateTexture2D(desc, [new SubresourceData((IntPtr)p, (uint)(NisCoefficients.FilterSize * sizeof(float)))]);
            return (tex, _gpu.Device.CreateShaderResourceView(tex));
        }
    }

    private static Config BuildConfig(int srcW, int srcH, int dstW, int dstH, double sharpnessIn)
    {
        // Port of NVScalerUpdateConfig() for SDR content, no viewport offsets.
        float sharpness = Math.Clamp((float)sharpnessIn, 0f, 1f);
        float slider = sharpness - 0.5f;
        float maxScale = slider >= 0f ? 1.25f : 1.75f;
        float minScale = slider >= 0f ? 1.25f : 1.0f;
        float limitScale = slider >= 0f ? 1.25f : 1.0f;

        const float minContrast = 2.0f, maxContrast = 10.0f;
        const float sharpStartY = 0.45f, sharpEndY = 0.9f;
        float strengthMin = MathF.Max(0f, 0.4f + slider * minScale * 1.2f);
        float strengthMax = 1.6f + slider * maxScale * 1.8f;
        float limitMin = MathF.Max(0.1f, 0.14f + slider * limitScale * 0.32f);
        float limitMax = 0.5f + slider * limitScale * 0.6f;

        return new Config
        {
            kInputViewportWidth = (uint)srcW,
            kInputViewportHeight = (uint)srcH,
            kOutputViewportWidth = (uint)dstW,
            kOutputViewportHeight = (uint)dstH,
            kSrcNormX = 1f / srcW,
            kSrcNormY = 1f / srcH,
            kDstNormX = 1f / dstW,
            kDstNormY = 1f / dstH,
            kScaleX = srcW / (float)dstW,
            kScaleY = srcH / (float)dstH,
            kDetectRatio = 2 * 1127f / 1024f,
            kDetectThres = 64f / 1024f,
            kMinContrastRatio = minContrast,
            kRatioNorm = 1f / (maxContrast - minContrast),
            kContrastBoost = 1f,
            kEps = 1f / 255f,
            kSharpStartY = sharpStartY,
            kSharpScaleY = 1f / (sharpEndY - sharpStartY),
            kSharpStrengthMin = strengthMin,
            kSharpStrengthScale = strengthMax - strengthMin,
            kSharpLimitMin = limitMin,
            kSharpLimitScale = limitMax - limitMin,
        };
    }

    /// <summary>Scales <paramref name="src"/> into an internal texture of the destination size and returns its SRV.</summary>
    public unsafe void Render(ID3D11ShaderResourceView src, int srcW, int srcH, Core.PixelRect dest, double sharpness,
        out ID3D11ShaderResourceView output)
    {
        EnsureOutput(dest.Width, dest.Height);

        var cfg = BuildConfig(srcW, srcH, dest.Width, dest.Height, sharpness);
        var ctx = _gpu.Context;
        var mapped = ctx.Map(_cb, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        System.Runtime.CompilerServices.Unsafe.Write((void*)mapped.DataPointer, cfg);
        ctx.Unmap(_cb, 0);

        ctx.CSSetShader(_gpu.GetComputeShader("Nis.hlsl", "NisMain"));
        ctx.CSSetConstantBuffer(0, _cb);
        ctx.CSSetSampler(0, _gpu.LinearSampler);
        ctx.CSSetShaderResource(0, src);
        ctx.CSSetShaderResource(1, _coefScale);
        ctx.CSSetShaderResource(2, _coefUsm);
        ctx.CSSetUnorderedAccessView(0, _outUav!);

        ctx.Dispatch((uint)((dest.Width + BlockWidth - 1) / BlockWidth),
                     (uint)((dest.Height + BlockHeight - 1) / BlockHeight), 1);

        // Unbind so the texture can be sampled by the next pass.
        ctx.CSSetUnorderedAccessView(0, null!);
        ctx.CSSetShaderResources(0, new ID3D11ShaderResourceView[3]);
        ctx.CSSetShader(null!);

        output = _outSrv!;
    }

    private void EnsureOutput(int w, int h)
    {
        if (_outTex != null && _outW == w && _outH == h) return;
        _outSrv?.Dispose();
        _outUav?.Dispose();
        _outTex?.Dispose();

        _outTex = _gpu.Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R8G8B8A8_UNorm, // typed UAV stores are mandatory for this format
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
        });
        _outUav = _gpu.Device.CreateUnorderedAccessView(_outTex);
        _outSrv = _gpu.Device.CreateShaderResourceView(_outTex);
        _outW = w;
        _outH = h;
    }

    public void Dispose()
    {
        _outSrv?.Dispose();
        _outUav?.Dispose();
        _outTex?.Dispose();
        _cb.Dispose();
        _coefScale.Dispose();
        _coefScaleTex.Dispose();
        _coefUsm.Dispose();
        _coefUsmTex.Dispose();
    }
}
