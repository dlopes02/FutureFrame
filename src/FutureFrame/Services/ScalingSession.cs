using System.Diagnostics;
using FutureFrame.Capture;
using FutureFrame.Core;
using FutureFrame.Interop;
using FutureFrame.Rendering;
using SharpGen.Runtime;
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
    FrameGenMode FrameGen,
    int AdaptiveTargetFps,
    string EngineLabel);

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
            Priority = ThreadPriority.Highest,
        };
        _thread.Start();
    }

    public void UpdateSettings(RenderSettings settings) => _settings = settings;

    private void RunLoop()
    {
        string? stopReason = null;
        Native.timeBeginPeriod(1);
        Native.SetRealTimeScheduling(true);
        IntPtr scheduling = Native.EnterGameScheduling();
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    RunSession();
                    break;
                }
                catch (SharpGenException ex) when (IsDeviceLost(ex) && attempt < 3 && !_cts.IsCancellationRequested)
                {
                    // Driver reset or update: everything was released, start again on the new device.
                    _cts.Token.WaitHandle.WaitOne(1000);
                }
            }
        }
        catch (Exception ex)
        {
            stopReason = ex.Message;
        }
        finally
        {
            Native.LeaveGameScheduling(scheduling);
            Native.SetRealTimeScheduling(false);
            Native.timeEndPeriod(1);
            SessionEnded?.Invoke(stopReason);
        }
    }

    private static bool IsDeviceLost(SharpGenException ex)
        => ex.ResultCode == Vortice.DXGI.ResultCode.DeviceRemoved || ex.ResultCode == Vortice.DXGI.ResultCode.DeviceReset ||
           ex.ResultCode == Vortice.DXGI.ResultCode.DeviceHung || ex.ResultCode == Vortice.DXGI.ResultCode.DriverInternalError;

    private void RunSession()
    {
        OverlayWindow? overlay = null;
        GpuContext? gpu = null;
        IDXGISwapChain1? swapChain = null;
        ID3D11RenderTargetView? backbufferRtv = null;
        HudRenderer? hud = null;
        Scaler? scaler = null;
        FrameInterpolator? interpolator = null;
        WindowCapture? capture = null;
        RenderTexture?[] history = [null, null];
        RenderTexture? incoming = null;
        RepeatedFrameFilter? frameFilter = null;
        RenderTexture? interpTex = null;

        try
        {
            if (!Native.IsWindow(_targetHwnd))
                throw new InvalidOperationException(Localization.Get("ErrWindowNoLongerExists"));

            if (!WindowCapture.IsSupported())
                throw new NotSupportedException(Localization.Get("ErrCaptureNotSupported"));

            var monRect = Native.GetMonitorRect(_targetHwnd);
            if (monRect.Width <= 0 || monRect.Height <= 0)
                throw new InvalidOperationException(Localization.Get("ErrMonitorNotDetermined"));

            gpu = GpuContext.Create(useWarp: false);
            gpu.RaisePriority();

            bool allowTearing = CheckTearingSupport(gpu.Device, out var dxgiFactory);
            const uint SwapBufferCount = 3;
            using (dxgiFactory)
            {
                // Use WS_EX_NOREDIRECTIONBITMAP + AllowTearing (verified 700+ FPS uncapped, zero GDI redirection bitmap, full click-through).
                overlay = new OverlayWindow(monRect, useDirectComposition: true);
                var scDesc = new SwapChainDescription1
                {
                    Width = (uint)monRect.Width,
                    Height = (uint)monRect.Height,
                    Format = Format.B8G8R8A8_UNorm,
                    Stereo = false,
                    SampleDescription = new SampleDescription(1, 0),
                    BufferUsage = Usage.RenderTargetOutput,
                    BufferCount = SwapBufferCount,
                    Scaling = Scaling.Stretch,
                    SwapEffect = SwapEffect.FlipDiscard,
                    AlphaMode = AlphaMode.Ignore,
                    Flags = allowTearing ? SwapChainFlags.AllowTearing : SwapChainFlags.None,
                };
                swapChain = dxgiFactory.CreateSwapChainForHwnd(gpu.Device, overlay.Hwnd, scDesc);
                dxgiFactory.MakeWindowAssociation(overlay.Hwnd, WindowAssociationFlags.IgnoreAltEnter);
            }

            hud = new HudRenderer();
            frameFilter = new RepeatedFrameFilter(gpu);
            scaler = new Scaler(gpu);
            interpolator = new FrameInterpolator(gpu, _settings.FrameGenEngine);

            int outW = monRect.Width;
            int outH = monRect.Height;
            RebindBackbuffer(gpu.Device, swapChain, ref backbufferRtv);

            var curSettings = _settings;
            ApplyCursorPolicy(curSettings);
            capture = new WindowCapture(gpu.Device, _targetHwnd, curSettings.CaptureCursor);

            int histIdx = -1;
            int srcW = 0, srcH = 0;
            bool lastCursorCap = curSettings.CaptureCursor;
            FrameGenMode lastFgMode = curSettings.FrameGen;
            FrameGenEngine lastFgEngine = curSettings.FrameGenEngine;
            int lastAdaptiveTarget = curSettings.AdaptiveTargetFps;

            var capFps = new FpsCounter(1.0);
            var outFps = new FpsCounter(1.0);
            var intervalEst = new FrameIntervalEstimator();
            var adaptivePacer = new AdaptiveFramePacer();
            var fixedPacer = new FixedFramePacer();
            var slots = new List<(long DueTicks, float Time)>(16);

            // Frames still to be shown for the current pair (e.g. for 4x: t=1/4, 2/4, 3/4, then the real frame t=1).
            var scheduledSteps = new Queue<(long DueTicks, float Time)>();
            long lastStatsEmit = Stopwatch.GetTimestamp();
            long statsPeriod = Stopwatch.Frequency / 4; // 4 Hz telemetry & periodic Win32 checks
            long currentStepTicks = Stopwatch.Frequency / 120;
            string hudText = "FutureFrame";

            using var timer = new FrameTimer();
            var waitHandles = new WaitHandle[] { capture.FrameEvent, _cts.Token.WaitHandle };
            var timedWaitHandles = new WaitHandle[] { capture.FrameEvent, _cts.Token.WaitHandle, timer };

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
                if (curSettings.FrameGen != lastFgMode || curSettings.FrameGenEngine != lastFgEngine)
                {
                    interpolator.SetEngine(curSettings.FrameGenEngine);
                    interpolator.Reset();
                    intervalEst.Reset();
                    adaptivePacer.Reset();
                    fixedPacer.Reset();
                    scheduledSteps.Clear();
                    lastFgMode = curSettings.FrameGen;
                    lastFgEngine = curSettings.FrameGenEngine;
                    lastAdaptiveTarget = curSettings.AdaptiveTargetFps;
                }
                else if (curSettings.AdaptiveTargetFps != lastAdaptiveTarget)
                {
                    adaptivePacer.Reset();
                    scheduledSteps.Clear();
                    lastAdaptiveTarget = curSettings.AdaptiveTargetFps;
                }

                // Hybrid wait: sleep until ~1ms before due time, then spin-wait briefly for jitter-free pacing.
                if (scheduledSteps.Count > 0)
                {
                    long due = scheduledSteps.Peek().DueTicks;
                    double remMs = (due - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
                    if (remMs > 1.5)
                    {
                        timer.Start(Math.Min(16, remMs - 1.0));
                        WaitHandle.WaitAny(timedWaitHandles, 100);
                    }
                    else if (remMs > 0)
                    {
                        while (!_cts.IsCancellationRequested && Stopwatch.GetTimestamp() < due)
                        {
                            if (capture.FrameEvent.WaitOne(0))
                            {
                                capture.FrameEvent.Set();
                                break;
                            }
                            Thread.SpinWait(64);
                        }
                    }
                }
                else
                {
                    WaitHandle.WaitAny(waitHandles, 100);
                }

                if (_cts.IsCancellationRequested)
                    break;

                long now = Stopwatch.GetTimestamp();

                // Copy a newly captured frame and give its buffer back to the capture right away.
                bool newFrame = false;
                using (var frame = capture.TryGetLatestFrame())
                {
                    if (frame != null)
                    {
                        using var rawTex = WindowCapture.GetTexture(frame);
                        var desc = rawTex.Description;
                        var (cx, cy, cw, ch) = capture.GetClientCrop((int)desc.Width, (int)desc.Height);
                        if (cw > 0 && ch > 0)
                        {
                            if (cw != srcW || ch != srcH)
                            {
                                srcW = cw;
                                srcH = ch;
                                interpolator.Reset();
                                fixedPacer.Reset();
                                adaptivePacer.Reset();
                            }

                            var slot = RenderTexture.Ensure(ref incoming, gpu.Device, cw, ch, Format.B8G8R8A8_UNorm);
                            var box = new Box(cx, cy, 0, cx + cw, cy + ch, 1);
                            gpu.Context.CopySubresourceRegion(slot.Texture, 0, 0, 0, 0, rawTex, 0, box);

                            newFrame = !(curSettings.FrameGen.IsEnabled() && frameFilter.ShouldSkip(
                                _targetHwnd, histIdx >= 0 ? history[histIdx] : null, slot));
                            if (newFrame)
                            {
                                histIdx = (histIdx + 1) & 1;
                                (history[histIdx], incoming) = (slot, history[histIdx]);
                                if (curSettings.FrameGen.IsEnabled()) capFps.Tick(now);
                                intervalEst.AddFrame(frame.SystemRelativeTime);
                            }
                        }
                    }
                }

                if (newFrame && history[histIdx] is { } newSlot)
                {
                    scheduledSteps.Clear();
                    slots.Clear();

                    if (curSettings.FrameGen.IsEnabled())
                    {
                        interpolator.PushFrame(newSlot.Srv, srcW, srcH);
                        // The real interval of the game/video must be known, so that its actual FPS is multiplied.
                        if (interpolator.CanInterpolate && intervalEst.HasEstimate)
                        {
                            if (curSettings.FrameGen == FrameGenMode.Adaptive)
                            {
                                adaptivePacer.Schedule(now, intervalEst.IntervalMs, curSettings.AdaptiveTargetFps,
                                    Stopwatch.Frequency, slots, out currentStepTicks);
                            }
                            else
                            {
                                fixedPacer.Schedule(now, intervalEst.IntervalMs, curSettings.FrameGen.Multiplier(),
                                    Stopwatch.Frequency, slots, out currentStepTicks);
                            }
                        }
                    }

                    if (slots.Count == 0)
                        slots.Add((now, 1f)); // nothing to generate: show the real frame now
                    foreach (var slot in slots)
                        scheduledSteps.Enqueue(slot);

                    // Motion is computed as soon as the pair is complete, not when its first frame is already due.
                    if (scheduledSteps.Count > 1 && history[histIdx ^ 1] is { } olderSlot)
                    {
                        interpolator.EnsureFlowComputed(olderSlot.Srv, newSlot.Srv);
                        gpu.Context.Flush();
                    }
                }

                // Present the next scheduled sub-frame when due (drop overdue intermediate frames to prevent lag buildup).
                now = Stopwatch.GetTimestamp();
                while (scheduledSteps.Count > 1 && scheduledSteps.Peek().Time < 0.99f && now > scheduledSteps.Peek().DueTicks + currentStepTicks)
                    scheduledSteps.Dequeue();

                if (scheduledSteps.Count > 0 && now >= scheduledSteps.Peek().DueTicks && histIdx >= 0 && history[histIdx] is { } curSlot)
                {
                    var (_, t) = scheduledSteps.Dequeue();
                    if (t <= 0.01f && history[histIdx ^ 1] is { } prev0)
                    {
                        PresentFrame(gpu, swapChain, backbufferRtv!, scaler, hud, prev0.Srv,
                            srcW, srcH, outW, outH, curSettings, hudText, allowTearing, outFps);
                    }
                    else if (t < 0.99f && interpolator.CanInterpolate && history[histIdx ^ 1] is { } prevSlot)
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

                // Without frame generation every capture is shown at once, so the cursor stays smooth, but captures that only
                // repeat the image do not count as FPS. Measured after presenting, so it delays nothing.
                if (newFrame && !curSettings.FrameGen.IsEnabled() && history[histIdx] is { } shown &&
                    !frameFilter.ShouldSkip(_targetHwnd, history[histIdx ^ 1], shown))
                {
                    capFps.Tick(now);
                    outFps.Tick(now);
                }

                // Periodic 4 Hz tasks: cursor policy, monitor move/resize check, telemetry & HUD text refresh.
                now = Stopwatch.GetTimestamp();
                if (now - lastStatsEmit >= statsPeriod)
                {
                    lastStatsEmit = now;
                    ApplyCursorPolicy(curSettings);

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
                            backbufferRtv?.Dispose();
                            backbufferRtv = null;
                            swapChain.ResizeBuffers(SwapBufferCount, (uint)outW, (uint)outH, Format.B8G8R8A8_UNorm,
                                allowTearing ? SwapChainFlags.AllowTearing : SwapChainFlags.None);
                            RebindBackbuffer(gpu.Device, swapChain, ref backbufferRtv);
                        }
                    }

                    if (srcW > 0 && srcH > 0)
                    {
                        double cFps = capFps.GetFps(now);
                        double oFps = outFps.GetFps(now);
                        double ftMs = oFps > 0.5 ? (1000.0 / oFps) : 0.0;
                        var dest = ScalingMath.ComputeDestRect(srcW, srcH, outW, outH,
                            curSettings.ScalingType, curSettings.ScaleMode, curSettings.CustomFactor);
                        double factor = ScalingMath.EffectiveFactor(srcW, srcH, dest);

                        string ftPart = curSettings.ShowFrametime && ftMs > 0 ? $" ({ftMs:0.0} ms)" : string.Empty;
                        string eng = interpolator.ActiveEngineShortLabel;
                        if (curSettings.FrameGen == FrameGenMode.Adaptive)
                        {
                            hudText = $"{cFps:0} → {oFps:0} FPS{ftPart}  |  {curSettings.ScalingType.ToString().ToUpperInvariant()} {factor:0.00}×  |  FG →{curSettings.AdaptiveTargetFps} {eng}";
                        }
                        else
                        {
                            int mult = curSettings.FrameGen.Multiplier();
                            hudText = mult > 1
                                ? $"{cFps:0} → {oFps:0} FPS{ftPart}  |  {curSettings.ScalingType.ToString().ToUpperInvariant()} {factor:0.00}×  |  FG {mult}× {eng}"
                                : $"{cFps:0} → {oFps:0} FPS{ftPart}  |  {curSettings.ScalingType.ToString().ToUpperInvariant()} {factor:0.00}×  |  {srcW}×{srcH} → {dest.Width}×{dest.Height}";
                        }

                        StatsUpdated?.Invoke(new SessionStats(
                            cFps, oFps, ftMs, srcW, srcH, dest.Width, dest.Height, factor,
                            curSettings.ScalingType, curSettings.FrameGen, curSettings.AdaptiveTargetFps, eng));
                    }
                }
            }
        }
        finally
        {
            CursorGuard.RestoreAll();
            capture?.Dispose();
            interpTex?.Dispose();
            history[0]?.Dispose();
            history[1]?.Dispose();
            incoming?.Dispose();
            frameFilter?.Dispose();
            interpolator?.Dispose();
            scaler?.Dispose();
            hud?.Dispose();
            backbufferRtv?.Dispose();
            swapChain?.Dispose();
            gpu?.Dispose();
            overlay?.Dispose();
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
            hud.Draw(gpu, backbufferRtv, hudText, settings.HudPosition, outW, outH);

        // VSync with frame generation never waits for the screen (that would hold back the capture): without the tearing
        // flag each frame still replaces the previous one only between two refreshes.
        uint sync = settings.VSync && !settings.FrameGen.IsEnabled() ? 1u : 0u;
        var flags = !settings.VSync && allowTearing ? PresentFlags.AllowTearing : PresentFlags.None;
        swapChain.Present(sync, flags).CheckError();
        if (settings.FrameGen.IsEnabled())
            outFps.Tick(Stopwatch.GetTimestamp());
    }

    private static void RebindBackbuffer(
        ID3D11Device device,
        IDXGISwapChain1 swapChain,
        ref ID3D11RenderTargetView? rtv)
    {
        rtv?.Dispose();
        using var backTex = swapChain.GetBuffer<ID3D11Texture2D>(0);
        rtv = device.CreateRenderTargetView(backTex);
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
