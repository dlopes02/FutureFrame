using Vortice.Direct3D11;
using Vortice.DXGI;

namespace FutureFrame.Rendering;

/// <summary>A 2D texture usable both as a shader input and as a render target.</summary>
public sealed class RenderTexture : IDisposable
{
    public ID3D11Texture2D Texture { get; }
    public ID3D11ShaderResourceView Srv { get; }
    public ID3D11RenderTargetView Rtv { get; }
    public int Width { get; }
    public int Height { get; }
    public Format Format { get; }

    public RenderTexture(ID3D11Device device, int width, int height, Format format)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        Format = format;
        Texture = device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)Width,
            Height = (uint)Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
        });
        Srv = device.CreateShaderResourceView(Texture);
        Rtv = device.CreateRenderTargetView(Texture);
    }

    public bool Matches(int width, int height, Format format)
        => Width == Math.Max(1, width) && Height == Math.Max(1, height) && Format == format;

    /// <summary>Re-creates <paramref name="tex"/> if it is null or has a different size/format.</summary>
    public static RenderTexture Ensure(ref RenderTexture? tex, ID3D11Device device, int width, int height, Format format)
    {
        if (tex == null || !tex.Matches(width, height, format))
        {
            tex?.Dispose();
            tex = new RenderTexture(device, width, height, format);
        }
        return tex;
    }

    public void Dispose()
    {
        Rtv.Dispose();
        Srv.Dispose();
        Texture.Dispose();
    }
}
