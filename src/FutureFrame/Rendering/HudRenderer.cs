using System.Numerics;
using FutureFrame.Core;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using AlphaMode = Vortice.DCommon.AlphaMode;
using FactoryType = Vortice.Direct2D1.FactoryType;

namespace FutureFrame.Rendering;

/// <summary>
/// Renders the FPS/frametime badge with Direct2D into a tiny cached offscreen texture ONLY when
/// the text changes (4x/sec), then composites it onto the swapchain backbuffer using pure D3D11
/// premultiplied alpha blending (eliminates expensive per-frame D3D11/Direct2D GPU sync flushes).
/// </summary>
public sealed class HudRenderer : IDisposable
{
    private const int BadgeHeight = 32;

    private readonly ID2D1Factory _d2dFactory;
    private readonly IDWriteFactory _dwFactory;
    private readonly IDWriteTextFormat _textFormat;

    private RenderTexture? _badgeTex;
    private ID2D1RenderTarget? _d2dTarget;
    private ID2D1SolidColorBrush? _bgBrush;
    private ID2D1SolidColorBrush? _borderBrush;
    private ID2D1SolidColorBrush? _dotBrush;
    private ID2D1SolidColorBrush? _textBrush;

    private string? _cachedText;
    private int _badgeWidth;

    public HudRenderer()
    {
        _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory>(FactoryType.SingleThreaded);
        _dwFactory = DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);
        _textFormat = _dwFactory.CreateTextFormat("Consolas", FontWeight.SemiBold, Vortice.DirectWrite.FontStyle.Normal, FontStretch.Normal, 13.5f);
        _textFormat.TextAlignment = TextAlignment.Leading;
        _textFormat.ParagraphAlignment = ParagraphAlignment.Center;
    }

    public static (float X, float Y) ComputeOrigin(HudPosition position, float badgeWidth, float badgeHeight, int screenW, int screenH, float margin = 16f)
    {
        float x = position is HudPosition.TopRight or HudPosition.BottomRight
            ? Math.Max(margin, screenW - badgeWidth - margin)
            : margin;
        float y = position is HudPosition.BottomLeft or HudPosition.BottomRight
            ? Math.Max(margin, screenH - badgeHeight - margin)
            : margin;
        return (x, y);
    }

    /// <summary>
    /// Updates the offscreen Direct2D badge texture if <paramref name="text"/> changed, then
    /// composites it onto <paramref name="target"/> using a single pure-D3D11 alpha-blended draw.
    /// </summary>
    public void Draw(GpuContext gpu, ID3D11RenderTargetView target, string text, HudPosition position, int screenW, int screenH)
    {
        if (string.IsNullOrEmpty(text)) return;

        if (_badgeTex == null || !string.Equals(_cachedText, text, StringComparison.Ordinal))
            RasterizeBadge(gpu.Device, text);

        if (_badgeTex == null || _badgeWidth <= 0) return;

        var (x, y) = ComputeOrigin(position, _badgeWidth, BadgeHeight, screenW, screenH);
        var vp = new Viewport(x, y, _badgeWidth, BadgeHeight);
        var cb = new Vector4(_badgeWidth, BadgeHeight, 1f / _badgeWidth, 1f / BadgeHeight);
        gpu.Draw(gpu.GetPixelShader("Scale.hlsl", "PSHudOverlay"), target, vp, cb, alphaBlend: true, _badgeTex.Srv);
    }

    private void RasterizeBadge(ID3D11Device device, string text)
    {
        using var layout = _dwFactory.CreateTextLayout(text, _textFormat, 1100f, BadgeHeight);
        const float padLeft = 26f;
        const float padRight = 13f;
        int w = Math.Clamp((int)Math.Ceiling(layout.Metrics.Width + padLeft + padRight), 64, 1150);

        if (_badgeTex == null || _badgeTex.Width != w)
        {
            ReleaseBadgeResources();
            _badgeTex = new RenderTexture(device, w, BadgeHeight, Format.B8G8R8A8_UNorm);
            using var surface = _badgeTex.Texture.QueryInterface<IDXGISurface>();
            var props = new RenderTargetProperties(
                RenderTargetType.Default,
                new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Premultiplied),
                96f, 96f, RenderTargetUsage.None, FeatureLevel.Default);
            _d2dTarget = _d2dFactory.CreateDxgiSurfaceRenderTarget(surface, props);
            _bgBrush = _d2dTarget.CreateSolidColorBrush(new Color4(0.06f, 0.13f, 0.12f, 0.86f));
            _borderBrush = _d2dTarget.CreateSolidColorBrush(new Color4(0.92f, 0.75f, 0.30f, 0.70f));
            _dotBrush = _d2dTarget.CreateSolidColorBrush(new Color4(0.50f, 0.85f, 0.71f, 1.0f));
            _textBrush = _d2dTarget.CreateSolidColorBrush(new Color4(0.95f, 0.97f, 0.96f, 1.0f));
        }

        _badgeWidth = w;
        _cachedText = text;

        var rect = new System.Drawing.RectangleF(0.75f, 0.75f, w - 1.5f, BadgeHeight - 1.5f);
        var rounded = new RoundedRectangle(rect, 7.5f, 7.5f);

        _d2dTarget!.BeginDraw();
        _d2dTarget.Clear(new Color4(0f, 0f, 0f, 0f));
        _d2dTarget.FillRoundedRectangle(rounded, _bgBrush!);
        _d2dTarget.DrawRoundedRectangle(rounded, _borderBrush!, 1.25f);
        _d2dTarget.FillEllipse(new Ellipse(new Vector2(13f, BadgeHeight * 0.5f), 4f, 4f), _dotBrush!);
        _d2dTarget.DrawTextLayout(new Vector2(padLeft, 0f), layout, _textBrush!, DrawTextOptions.NoSnap);
        _d2dTarget.EndDraw();
    }

    private void ReleaseBadgeResources()
    {
        _textBrush?.Dispose();
        _dotBrush?.Dispose();
        _borderBrush?.Dispose();
        _bgBrush?.Dispose();
        _d2dTarget?.Dispose();
        _badgeTex?.Dispose();
        _textBrush = null;
        _dotBrush = null;
        _borderBrush = null;
        _bgBrush = null;
        _d2dTarget = null;
        _badgeTex = null;
    }

    public void Dispose()
    {
        ReleaseBadgeResources();
        _textFormat.Dispose();
        _dwFactory.Dispose();
        _d2dFactory.Dispose();
    }
}
