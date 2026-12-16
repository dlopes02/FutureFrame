using System.Numerics;
using System.Runtime.InteropServices;
using FutureFrame.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace FutureFrame.Rendering;

/// <summary>Resizes a source texture into a destination rectangle of a render target.</summary>
public sealed class Scaler : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ScaleConstants
    {
        public Vector4 SrcSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FsrConstants
    {
        public Vector4 Con0;
        public Vector2 DestOffset;
        public float Sharpness;
        public float Pad0;
        public Int2 SrcMax;
        public Int2 Pad1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Int2(int x, int y)
    {
        public int X = x, Y = y;
    }

    private readonly GpuContext _gpu;
    private RenderTexture? _intermediate;
    private NisResources? _nis;

    public const Format IntermediateFormat = Format.B8G8R8A8_UNorm;

    public Scaler(GpuContext gpu)
    {
        _gpu = gpu;
    }

    /// <summary>Converts the 0..1 UI slider to the RCAS attenuation constant (exp2(-stops)).</summary>
    public static float SharpnessToRcas(double sharpness)
    {
        double stops = (1.0 - Math.Clamp(sharpness, 0, 1)) * 2.0;
        return (float)Math.Pow(2.0, -stops);
    }

    /// <summary>
    /// Draws <paramref name="src"/> (srcW x srcH) into <paramref name="dest"/> of <paramref name="target"/>.
    /// The caller is responsible for clearing the area outside of <paramref name="dest"/>.
    /// </summary>
    public void Render(ID3D11ShaderResourceView src, int srcW, int srcH, ID3D11RenderTargetView target,
        PixelRect dest, RenderSettings settings)
    {
        if (dest.IsEmpty || srcW <= 0 || srcH <= 0) return;

        var destViewport = new Viewport(dest.X, dest.Y, dest.Width, dest.Height);
        var scaleCb = new ScaleConstants { SrcSize = new Vector4(srcW, srcH, 1f / srcW, 1f / srcH) };
        bool sharpen = settings.Sharpness > 0.001;

        var type = settings.ScalingType;
        if (type == ScalingType.Nis)
        {
            if (NisResources.IsScaleSupported(srcW, srcH, dest.Width, dest.Height))
            {
                _nis ??= new NisResources(_gpu);
                _nis.Render(src, srcW, srcH, dest, settings.Sharpness, out var nisOut);
                var copyCb = new ScaleConstants { SrcSize = new Vector4(dest.Width, dest.Height, 1f / dest.Width, 1f / dest.Height) };
                _gpu.Draw(_gpu.GetPixelShader("Scale.hlsl", "PSPoint"), target, destViewport, copyCb, nisOut);
                return;
            }
            type = ScalingType.Fsr; // NIS only supports up to 2x (and no downscaling)
        }

        switch (type)
        {
            case ScalingType.Off:
            case ScalingType.Nearest:
            case ScalingType.Integer:
                _gpu.Draw(_gpu.GetPixelShader("Scale.hlsl", "PSPoint"), target, destViewport, scaleCb, src);
                break;

            case ScalingType.Bilinear:
            case ScalingType.Bicubic:
            {
                string entry = type == ScalingType.Bilinear ? "PSBilinear" : "PSBicubic";
                var ps = _gpu.GetPixelShader("Scale.hlsl", entry);
                if (!sharpen)
                {
                    _gpu.Draw(ps, target, destViewport, scaleCb, src);
                }
                else
                {
                    var mid = RenderTexture.Ensure(ref _intermediate, _gpu.Device, dest.Width, dest.Height, IntermediateFormat);
                    _gpu.Draw(ps, mid.Rtv, new Viewport(0, 0, dest.Width, dest.Height), scaleCb, src);
                    Rcas(mid, target, dest, settings.Sharpness);
                }
                break;
            }

            case ScalingType.Fsr:
            {
                // Fast path for 1:1 (no upscaling needed, e.g. Frame Generation only): skip 12-tap EASU completely.
                if (srcW == dest.Width && srcH == dest.Height)
                {
                    if (sharpen)
                        RcasSrv(src, srcW, srcH, target, dest, settings.Sharpness);
                    else
                        _gpu.Draw(_gpu.GetPixelShader("Scale.hlsl", "PSPoint"), target, destViewport, scaleCb, src);
                    break;
                }

                float sx = (float)srcW / dest.Width, sy = (float)srcH / dest.Height;
                if (!sharpen)
                {
                    // Single-pass EASU directly into the swapchain backbuffer (zero intermediate texture).
                    var directCb = new FsrConstants
                    {
                        Con0 = new Vector4(sx, sy, 0.5f * sx - 0.5f, 0.5f * sy - 0.5f),
                        DestOffset = new Vector2(dest.X, dest.Y),
                        SrcMax = new Int2(srcW - 1, srcH - 1),
                    };
                    _gpu.Draw(_gpu.GetPixelShader("Fsr.hlsl", "PSEasu"), target, destViewport, directCb, src);
                }
                else
                {
                    var mid = RenderTexture.Ensure(ref _intermediate, _gpu.Device, dest.Width, dest.Height, IntermediateFormat);
                    var easuCb = new FsrConstants
                    {
                        Con0 = new Vector4(sx, sy, 0.5f * sx - 0.5f, 0.5f * sy - 0.5f),
                        DestOffset = Vector2.Zero,
                        SrcMax = new Int2(srcW - 1, srcH - 1),
                    };
                    _gpu.Draw(_gpu.GetPixelShader("Fsr.hlsl", "PSEasu"), mid.Rtv,
                        new Viewport(0, 0, dest.Width, dest.Height), easuCb, src);
                    Rcas(mid, target, dest, settings.Sharpness);
                }
                break;
            }
        }
    }

    private void Rcas(RenderTexture input, ID3D11RenderTargetView target, PixelRect dest, double sharpness)
        => RcasSrv(input.Srv, input.Width, input.Height, target, dest, sharpness);

    private void RcasSrv(ID3D11ShaderResourceView srv, int width, int height, ID3D11RenderTargetView target, PixelRect dest, double sharpness)
    {
        var cb = new FsrConstants
        {
            DestOffset = new Vector2(dest.X, dest.Y),
            Sharpness = SharpnessToRcas(sharpness),
            SrcMax = new Int2(width - 1, height - 1),
        };
        _gpu.Draw(_gpu.GetPixelShader("Fsr.hlsl", "PSRcas"), target,
            new Viewport(dest.X, dest.Y, dest.Width, dest.Height), cb, srv);
    }

    public void Dispose()
    {
        _nis?.Dispose();
        _nis = null;
        _intermediate?.Dispose();
        _intermediate = null;
    }
}
