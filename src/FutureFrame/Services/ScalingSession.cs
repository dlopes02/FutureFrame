using System.Diagnostics;
using FutureFrame.Capture;
using FutureFrame.Core;
using FutureFrame.Interop;
using FutureFrame.Rendering;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace FutureFrame.Services;

public sealed record SessionStats(
    double CaptureFps,
    double OutputFps,
    double FrametimeMs,
    int SourceWidth,
    int SourceHeight,
    int OutputWidth,
    int OutputHeight,
    double ScaleFactor,
    ScalingType ScalingType,
    FrameGenMode FrameGen);

/// <summary>
/// Manages an active upscaling + frame-generation session on a dedicated render thread.
/// Settings can be updated atomically at runtime via <see cref="UpdateSettings"/>.
/// </summary>
public sealed class ScalingSession : IDisposable
{
    private readonly IntPtr _targetHwnd;
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _thread;
    private volatile RenderSettings _settings;
    private int _disposed;

    public IntPtr TargetHwnd => _targetHwnd;
    public bool IsRunning => _thread.IsAlive && !_cts.IsCancellationRequested;

    public event Action<SessionStats>? StatsUpdated;
    public event Action<string?>? SessionEnded;

    public ScalingSession(IntPtr targetHwnd, RenderSettings initialSettings)
    {
        _targetHwnd = targetHwnd;
        _settings = initialSettings;
        _thread = new Thread(RunLoop)
        {
            Name = "FutureFrame.RenderThread",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();
    }

    public void UpdateSettings(RenderSettings settings) => _settings = settings;

    private void RunLoop()
    {
        string? stopReason = null;
        Native.timeBeginPeriod(1);

        OverlayWindow? overlay = null;
        GpuContext? gpu = null;
        IDXGISwapChain1? swapChain = null;
        ID3D11RenderTargetView? backbufferRtv = null;
        HudRenderer? hud = null;
        Scaler? scaler = null;
        FrameInterpolator? interpolator = null;
        WindowCapture? capture = null;
        RenderTexture?[] history = [null, null];
        RenderTexture? interpTex = null;

        try
        {
            if (!Native.IsWindow(_targetHwnd))
                throw new InvalidOperationException("A janela selecionada já não existe.");

            if (!WindowCapture.IsSupported())
                throw new NotSupportedException("Windows.Graphics.Capture não é suportado neste sistema.");

            var monRect = Native.GetMonitorRect(_targetHwnd);
            if (monRect.Width <= 0 || monRect.Height <= 0)
                throw new InvalidOperationException("Não foi possível determinar o monitor de destino.");

            overlay = new OverlayWindow(monRect);
            gpu = GpuContext.Create(useWarp: false);

            bool allowTearing = CheckTearingSupport(gpu.Device, out var dxgiFactory);
            using (dxgiFactory)
            {
                var scDesc = new SwapChainDescription1
                {
                    Width = (uint)monRect.Width,
                    Height = (uint)monRect.Height,
                    Format = Format.B8G8R8A8_UNorm,
                    Stereo = false,
                    SampleDescription = new SampleDescription(1, 0),
                    BufferUsage = Usage.RenderTargetOutput,
                    BufferCount = 2,
                    Scaling = Scaling.Stretch,
                    SwapEffect = SwapEffect.FlipDiscard,
                    AlphaMode = AlphaMode.Ignore,
                    Flags = allowTearing ? SwapChainFlags.AllowTearing : SwapChainFlags.None,
                };
                swapChain = dxgiFactory.CreateSwapChainForHwnd(gpu.Device, overlay.Hwnd, scDesc);
                dxgiFactory.MakeWindowAssociation(overlay.Hwnd, WindowAssociationFlags.IgnoreAltEnter);
            }

            if (swapChain.QueryInterfaceOrNull<IDXGISwapChain2>() is { } sc2)
            {
                using (sc2)
                {
                    try { sc2.MaximumFrameLatency = 1; } catch { }
                }
            }

            hud = new HudRenderer();
            scaler = new Scaler(gpu);
            interpolator = new FrameInterpolator(gpu);

            int outW = monRect.Width;
            int outH = monRect.Height;
            RebindBackbuffer(gpu.Device, swapChain, hud, ref backbufferRtv);

            var curSettings = _settings;
            ApplyCursorPolicy(curSettings);
            capture = new WindowCapture(gpu.Device, _targetHwnd, curSettings.CaptureCursor);

            int histIdx = -1;
            int srcW = 0, srcH = 0;
            bool lastCursorCap = curSettings.CaptureCursor;
            FrameGenMode lastFgMode = curSettings.FrameGen;

            var capFps = new FpsCounter(1.0);
            var outFps = new FpsCounter(1.0);
            var intervalEst = new FrameIntervalEstimator();

            // Scheduled sub-frames for X2 (1 remaining: real frame at t=1) and X3 (2 remaining: interp at t=2/3, then real at t=1).
            var scheduledSteps = new Queue<(long DueTicks, float Time)>();
            long lastStatsEmit = Stopwatch.GetTimestamp();
            long statsPeriod = Stopwatch.Frequency / 4; // 4 Hz telemetry
            string hudText = "FutureFrame";

            var waitHandles = new WaitHandle[] { capture.FrameEvent, _cts.Token.WaitHandle };

            while (!_cts.IsCancellationRequested)
            {
                if (!OverlayWindow.PumpMessages() || capture.IsClosed || !Native.IsWindow(_targetHwnd))
                    break;

                curSettings = _settings;
                if (curSettings.CaptureCursor != lastCursorCap)
                {
                    capture.SetCursorCapture(curSettings.CaptureCursor);
                    lastCursorCap = curSettings.CaptureCursor;
                }
                if (curSettings.FrameGen != lastFgMode)
                {
                    interpolator.Reset();
                    intervalEst.Reset();
                    scheduledSteps.Clear();
                    lastFgMode = curSettings.FrameGen;
                }
                ApplyCursorPolicy(curSettings);

                // Follow target window if it moved to another monitor or resolution changed.
                var newMon = Native.GetMonitorRect(_targetHwnd);
                if (newMon.Width > 0 && newMon.Height > 0 &&
                    (newMon.Width != outW || newMon.Height != outH || newMon.Left != monRect.Left || newMon.Top != monRect.Top))
                {
                    monRect = newMon;
                    overlay.ResizeTo(monRect);
                    if (newMon.Width != outW || newMon.Height != outH)
                    {
                        outW = newMon.Width;
                        outH = newMon.Height;
                        hud.ReleaseTarget();
                        backbufferRtv?.Dispose();
                        backbufferRtv = null;
                        swapChain.ResizeBuffers(2, (uint)outW, (uint)outH, Format.B8G8R8A8_UNorm,
                            allowTearing ? SwapChainFlags.AllowTearing : SwapChainFlags.None);
                        RebindBackbuffer(gpu.Device, swapChain, hud, ref backbufferRtv);
                    }
                }

                // Wait until either a new captured frame arrives or the next scheduled sub-frame is due.
                int waitMs = 16;
                if (scheduledSteps.Count > 0)
                {
                    double remMs = (scheduledSteps.Peek().DueTicks - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
                    waitMs = remMs <= 0.25 ? 0 : (int)Math.Min(16, Math.Ceiling(remMs));
                }

                if (waitMs > 0)
                    WaitHandle.WaitAny(waitHandles, waitMs);

                if (_cts.IsCancellationRequested)
                    break;

                long now = Stopwatch.GetTimestamp();

                // Check for a newly captured frame.
                using var frame = capture.TryGetLatestFrame();
                if (frame != null)
                {
                    scheduledSteps.Clear();

                    using var rawTex = WindowCapture.GetTexture(frame);
                    var desc = rawTex.Description;
                    var (cx, cy, cw, ch) = WindowCapture.GetClientCrop(_targetHwnd, (int)desc.Width, (int)desc.Height);

                    if (cw > 0 && ch > 0)
                    {
                        if (cw != srcW || ch != srcH)
                        {
                            srcW = cw;
                            srcH = ch;
                            interpolator.Reset();
                        }

                        histIdx = (histIdx + 1) & 1;
                        var dstSlot = RenderTexture.Ensure(ref history[histIdx], gpu.Device, cw, ch, Format.B8G8R8A8_UNorm);
                        var box = new Box(cx, cy, 0, cx + cw, cy + ch, 1);
                        gpu.Context.CopySubresourceRegion(dstSlot.Texture, 0, 0, 0, 0, rawTex, 0, box);

                        capFps.Tick(now);
                        intervalEst.AddFrame(frame.SystemRelativeTime);

                        if (curSettings.FrameGen is FrameGenMode.X2 or FrameGenMode.X3)
                        {
                            interpolator.PushFrame(dstSlot.Srv, srcW, srcH);
                            if (interpolator.CanInterpolate && history[histIdx ^ 1] is { } prevSlot)
                            {
                                var mid = RenderTexture.Ensure(ref interpTex, gpu.Device, srcW, srcH, Format.B8G8R8A8_UNorm);
                                bool isX3 = curSettings.FrameGen == FrameGenMode.X3;
                                float firstT = isX3 ? (1f / 3f) : 0.5f;

                                interpolator.Interpolate(prevSlot.Srv, dstSlot.Srv, mid, firstT);
                                PresentFrame(gpu, swapChain, backbufferRtv!, scaler, hud, mid.Srv,
                                    srcW, srcH, outW, outH, curSettings, hudText, allowTearing, outFps);

                                long anchor = Stopwatch.GetTimestamp();
                                if (isX3)
                                {
                                    double stepMs = Math.Clamp(intervalEst.IntervalMs / 3.0, 2.0, 20.0);
                                    long stepTicks = (long)(stepMs * Stopwatch.Frequency / 1000.0);
                                    scheduledSteps.Enqueue((anchor + stepTicks, 2f / 3f));
                                    scheduledSteps.Enqueue((anchor + stepTicks * 2, 1f));
                                }
                                else
                                {
                                    double halfMs = Math.Clamp(intervalEst.IntervalMs * 0.5, 2.0, 25.0);
                                    scheduledSteps.Enqueue((anchor + (long)(halfMs * Stopwatch.Frequency / 1000.0), 1f));
                                }
                            }
                            else
                            {
                                PresentFrame(gpu, swapChain, backbufferRtv!, scaler, hud, dstSlot.Srv,
                                    srcW, srcH, outW, outH, curSettings, hudText, allowTearing, outFps);
                            }
                        }
                        else
                        {
                            PresentFrame(gpu, swapChain, backbufferRtv!, scaler, hud, dstSlot.Srv,
                                srcW, srcH, outW, outH, curSettings, hudText, allowTearing, outFps);
                        }
                    }
                }

                // Present the next scheduled sub-frame (interpolated t=2/3 or real frame t=1) when due.
                now = Stopwatch.GetTimestamp();
                if (scheduledSteps.Count > 0 && now >= scheduledSteps.Peek().DueTicks && histIdx >= 0 && history[histIdx] is { } curSlot)
                {
                    var (_, t) = scheduledSteps.Dequeue();
                    if (t < 0.99f && interpolator.CanInterpolate && history[histIdx ^ 1] is { } prevSlot)
                    {
                        var mid = RenderTexture.Ensure(ref interpTex, gpu.Device, srcW, srcH, Format.B8G8R8A8_UNorm);
                        interpolator.Interpolate(prevSlot.Srv, curSlot.Srv, mid, t);
                        PresentFrame(gpu, swapChain, backbufferRtv!, scaler, hud, mid.Srv,
                            srcW, srcH, outW, outH, curSettings, hudText, allowTearing, outFps);
                    }
                    else
                    {
                        PresentFrame(gpu, swapChain, backbufferRtv!, scaler, hud, curSlot.Srv,
                            srcW, srcH, outW, outH, curSettings, hudText, allowTearing, outFps);
                    }
                }

                // Emit telemetry & refresh HUD text 4 times per second.
                now = Stopwatch.GetTimestamp();
                if (now - lastStatsEmit >= statsPeriod && srcW > 0 && srcH > 0)
                {
                    lastStatsEmit = now;
                    double cFps = capFps.GetFps(now);
                    double oFps = outFps.GetFps(now);
                    double ftMs = oFps > 0.5 ? (1000.0 / oFps) : 0.0;
                    var dest = ScalingMath.ComputeDestRect(srcW, srcH, outW, outH,
                        curSettings.ScalingType, curSettings.ScaleMode, curSettings.CustomFactor);
                    double factor = ScalingMath.EffectiveFactor(srcW, srcH, dest);

                    string ftPart = curSettings.ShowFrametime && ftMs > 0 ? $" ({ftMs:0.0} ms)" : string.Empty;
                    hudText = curSettings.FrameGen != FrameGenMode.Off
                        ? $"{cFps:0} → {oFps:0} FPS{ftPart}  |  {curSettings.ScalingType.ToString().ToUpperInvariant()} {factor:0.00}×  |  FG {(curSettings.FrameGen == FrameGenMode.X3 ? "3×" : "2×")}"
                        : $"{oFps:0} FPS{ftPart}  |  {curSettings.ScalingType.ToString().ToUpperInvariant()} {factor:0.00}×  |  {srcW}×{srcH} → {dest.Width}×{dest.Height}";

                    StatsUpdated?.Invoke(new SessionStats(
                        cFps, oFps, ftMs, srcW, srcH, dest.Width, dest.Height, factor,
                        curSettings.ScalingType, curSettings.FrameGen));
                }
            }
        }
        catch (Exception ex)
        {
            stopReason = ex.Message;
        }
        finally
        {
            CursorGuard.RestoreAll();
            capture?.Dispose();
            interpTex?.Dispose();
            history[0]?.Dispose();
            history[1]?.Dispose();
            interpolator?.Dispose();
            scaler?.Dispose();
            hud?.Dispose();
            backbufferRtv?.Dispose();
            swapChain?.Dispose();
            gpu?.Dispose();
            overlay?.Dispose();
            Native.timeEndPeriod(1);

            SessionEnded?.Invoke(stopReason);
        }
    }

    private void ApplyCursorPolicy(RenderSettings settings)
    {
        if (settings.HideSystemCursor)
            CursorGuard.HideSystemCursor();
        else
            CursorGuard.ShowSystemCursor();

        if (settings.ClipCursor && Native.GetForegroundWindow() == _targetHwnd &&
            Native.TryGetClientScreenRect(_targetHwnd, out var clientRect))
        {
            CursorGuard.Clip(clientRect);
        }
        else
        {
            CursorGuard.Unclip();
        }
    }

    private static void PresentFrame(
        GpuContext gpu,
        IDXGISwapChain1 swapChain,
        ID3D11RenderTargetView backbufferRtv,
        Scaler scaler,
        HudRenderer hud,
        ID3D11ShaderResourceView srcSrv,
        int srcW,
        int srcH,
        int outW,
        int outH,
        RenderSettings settings,
        string hudText,
        bool allowTearing,
        FpsCounter outFps)
    {
        var dest = ScalingMath.ComputeDestRect(srcW, srcH, outW, outH,
            settings.ScalingType, settings.ScaleMode, settings.CustomFactor);

        gpu.Context.ClearRenderTargetView(backbufferRtv, new Color4(0f, 0f, 0f, 1f));
        scaler.Render(srcSrv, srcW, srcH, backbufferRtv, dest, settings);

        if (settings.ShowFps)
            hud.Draw(hudText, settings.HudPosition, outW, outH);

        uint sync = settings.VSync ? 1u : 0u;
        var flags = (!settings.VSync && allowTearing) ? PresentFlags.AllowTearing : PresentFlags.None;
        swapChain.Present(sync, flags);
        outFps.Tick(Stopwatch.GetTimestamp());
    }

    private static void RebindBackbuffer(
        ID3D11Device device,
        IDXGISwapChain1 swapChain,
        HudRenderer hud,
        ref ID3D11RenderTargetView? rtv)
    {
        rtv?.Dispose();
        using var backTex = swapChain.GetBuffer<ID3D11Texture2D>(0);
        rtv = device.CreateRenderTargetView(backTex);
        using var surface = swapChain.GetBuffer<IDXGISurface>(0);
        hud.AttachBackbuffer(surface);
    }

    private static bool CheckTearingSupport(ID3D11Device device, out IDXGIFactory2 factory)
    {
        using var dxgiDevice = device.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        factory = adapter.GetParent<IDXGIFactory2>();

        if (factory.QueryInterfaceOrNull<IDXGIFactory5>() is { } f5)
        {
            using (f5)
            {
                try { return f5.PresentAllowTearing; }
                catch { return false; }
            }
        }
        return false;
    }

    public void Stop()
    {
        _cts.Cancel();
        if (_thread.IsAlive && Thread.CurrentThread != _thread)
            _thread.Join(TimeSpan.FromSeconds(2));
        CursorGuard.RestoreAll();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Stop();
        _cts.Dispose();
    }
}
