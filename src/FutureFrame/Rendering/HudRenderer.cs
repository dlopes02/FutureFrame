using FutureFrame.Core;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using AlphaMode = Vortice.DCommon.AlphaMode;
using FactoryType = Vortice.Direct2D1.FactoryType;

namespace FutureFrame.Rendering;

/// <summary>
/// Draws a lightweight Direct2D / DirectWrite FPS, frametime and scaling badge onto any corner
/// of the swapchain backbuffer. Caches the DirectWrite text layout across identical HUD strings.
/// </summary>
public sealed class HudRenderer : IDisposable
{
    private readonly ID2D1Factory _d2dFactory;
    private readonly IDWriteFactory _dwFactory;
    private readonly IDWriteTextFormat _textFormat;

    private ID2D1RenderTarget? _target;
    private ID2D1SolidColorBrush? _bgBrush;
    private ID2D1SolidColorBrush? _borderBrush;
    private ID2D1SolidColorBrush? _dotBrush;
    private ID2D1SolidColorBrush? _textBrush;

    private string? _cachedText;
    private IDWriteTextLayout? _cachedLayout;
    private float _cachedWidth;

    public HudRenderer()
    {
        _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory>(FactoryType.SingleThreaded);
        _dwFactory = DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);
        // Consolas is guaranteed on every Windows 10/11 install and keeps FPS/ms digits tabular (no width jitter).
        _textFormat = _dwFactory.CreateTextFormat("Consolas", FontWeight.SemiBold, Vortice.DirectWrite.FontStyle.Normal, FontStretch.Normal, 13.5f);
        _textFormat.TextAlignment = TextAlignment.Leading;
        _textFormat.ParagraphAlignment = ParagraphAlignment.Center;
    }

    public void AttachBackbuffer(IDXGISurface surface)
    {
        ReleaseTarget();
        var props = new RenderTargetProperties(
            RenderTargetType.Default,
            new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Premultiplied),
            96f, 96f, RenderTargetUsage.None, FeatureLevel.Default);

        _target = _d2dFactory.CreateDxgiSurfaceRenderTarget(surface, props);
        _bgBrush = _target.CreateSolidColorBrush(new Color4(0.04f, 0.07f, 0.13f, 0.84f));
        _borderBrush = _target.CreateSolidColorBrush(new Color4(0.22f, 0.74f, 0.97f, 0.65f));
        _dotBrush = _target.CreateSolidColorBrush(new Color4(0.13f, 0.77f, 0.37f, 1.0f));
        _textBrush = _target.CreateSolidColorBrush(new Color4(0.94f, 0.97f, 1.0f, 1.0f));
    }

    public void ReleaseTarget()
    {
        _textBrush?.Dispose();
        _dotBrush?.Dispose();
        _borderBrush?.Dispose();
        _bgBrush?.Dispose();
        _target?.Dispose();
        _textBrush = null;
        _dotBrush = null;
        _borderBrush = null;
        _bgBrush = null;
        _target = null;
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

    public void Draw(string text, HudPosition position = HudPosition.TopLeft, int screenW = 1920, int screenH = 1080)
    {
        if (_target == null || _bgBrush == null || _borderBrush == null || _dotBrush == null || _textBrush == null || string.IsNullOrEmpty(text))
            return;

        if (_cachedLayout == null || !string.Equals(_cachedText, text, StringComparison.Ordinal))
        {
            _cachedLayout?.Dispose();
            _cachedText = text;
            _cachedLayout = _dwFactory.CreateTextLayout(text, _textFormat, 1100f, 32f);
            _cachedWidth = _cachedLayout.Metrics.Width;
        }

        const float padLeft = 26f;
        const float padRight = 13f;
        const float h = 32f;
        float w = _cachedWidth + padLeft + padRight;

        var (x, y) = ComputeOrigin(position, w, h, screenW, screenH);
        var rect = new System.Drawing.RectangleF(x, y, w, h);
        var rounded = new RoundedRectangle(rect, 8f, 8f);

        _target.BeginDraw();
        _target.FillRoundedRectangle(rounded, _bgBrush);
        _target.DrawRoundedRectangle(rounded, _borderBrush, 1.25f);
        _target.FillEllipse(new Ellipse(new System.Numerics.Vector2(x + 13f, y + h * 0.5f), 4f, 4f), _dotBrush);
        _target.DrawTextLayout(new System.Numerics.Vector2(x + padLeft, y), _cachedLayout, _textBrush, DrawTextOptions.NoSnap);
        _target.EndDraw();
    }

    public void Dispose()
    {
        _cachedLayout?.Dispose();
        _cachedLayout = null;
        ReleaseTarget();
        _textFormat.Dispose();
        _dwFactory.Dispose();
        _d2dFactory.Dispose();
    }
}
