using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using AlphaMode = Vortice.DCommon.AlphaMode;
using FactoryType = Vortice.Direct2D1.FactoryType;

namespace FutureFrame.Rendering;

/// <summary>
/// Draws a lightweight Direct2D / DirectWrite FPS and scaling badge onto the swapchain backbuffer.
/// Caches the DirectWrite text layout across identical HUD strings for zero per-frame allocations.
/// </summary>
public sealed class HudRenderer : IDisposable
{
    private readonly ID2D1Factory _d2dFactory;
    private readonly IDWriteFactory _dwFactory;
    private readonly IDWriteTextFormat _textFormat;

    private ID2D1RenderTarget? _target;
    private ID2D1SolidColorBrush? _bgBrush;
    private ID2D1SolidColorBrush? _borderBrush;
    private ID2D1SolidColorBrush? _textBrush;

    private string? _cachedText;
    private IDWriteTextLayout? _cachedLayout;
    private float _cachedWidth;

    public HudRenderer()
    {
        _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory>(FactoryType.SingleThreaded);
        _dwFactory = DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);
        // Consolas is guaranteed on every Windows 10/11 install and keeps FPS digits tabular (no width jitter).
        _textFormat = _dwFactory.CreateTextFormat("Consolas", FontWeight.SemiBold, Vortice.DirectWrite.FontStyle.Normal, FontStretch.Normal, 14f);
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
        _bgBrush = _target.CreateSolidColorBrush(new Color4(0.05f, 0.07f, 0.11f, 0.78f));
        _borderBrush = _target.CreateSolidColorBrush(new Color4(0.22f, 0.74f, 0.97f, 0.65f));
        _textBrush = _target.CreateSolidColorBrush(new Color4(0.93f, 0.96f, 1.0f, 1.0f));
    }

    public void ReleaseTarget()
    {
        _textBrush?.Dispose();
        _borderBrush?.Dispose();
        _bgBrush?.Dispose();
        _target?.Dispose();
        _textBrush = null;
        _borderBrush = null;
        _bgBrush = null;
        _target = null;
    }

    public void Draw(string text)
    {
        if (_target == null || _bgBrush == null || _borderBrush == null || _textBrush == null || string.IsNullOrEmpty(text))
            return;

        if (_cachedLayout == null || !string.Equals(_cachedText, text, StringComparison.Ordinal))
        {
            _cachedLayout?.Dispose();
            _cachedText = text;
            _cachedLayout = _dwFactory.CreateTextLayout(text, _textFormat, 1000f, 30f);
            _cachedWidth = _cachedLayout.Metrics.Width;
        }

        const float padX = 12f;
        const float x = 16f, y = 16f, h = 30f;
        float w = _cachedWidth + padX * 2f;

        var rect = new System.Drawing.RectangleF(x, y, w, h);
        var rounded = new RoundedRectangle(rect, 7f, 7f);

        _target.BeginDraw();
        _target.FillRoundedRectangle(rounded, _bgBrush);
        _target.DrawRoundedRectangle(rounded, _borderBrush, 1.25f);
        _target.DrawTextLayout(new System.Numerics.Vector2(x + padX, y), _cachedLayout, _textBrush, DrawTextOptions.NoSnap);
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
