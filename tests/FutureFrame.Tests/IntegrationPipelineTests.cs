using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using FutureFrame.Core;
using FutureFrame.Rendering;
using FutureFrame.ViewModels;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Xunit;

namespace FutureFrame.Tests;

public class IntegrationPipelineTests
{
    [Fact]
    public void EndToEnd_FrameGen2x_Plus_FsrUpscaling_And_HudOverlay_ProducesValidOutput()
    {
        using var gpu = GpuContext.Create(useWarp: true);
        using var interpolator = new FrameInterpolator(gpu);
        using var scaler = new Scaler(gpu);
        using var hud = new HudRenderer();

        const int srcW = 256, srcH = 144;
        const int outW = 512, outH = 320; // 16:10 output -> letterboxed 512x288 (Y=16..304)

        using var frame0 = CreateMovingSquare(gpu, srcW, srcH, squareX: 80);
        using var frame1 = CreateMovingSquare(gpu, srcW, srcH, squareX: 104);
        using var midFrame = new RenderTexture(gpu.Device, srcW, srcH, Format.B8G8R8A8_UNorm);
        using var output = new RenderTexture(gpu.Device, outW, outH, Format.B8G8R8A8_UNorm);

        // 1. Push two frames and synthesize the t=0.5 intermediate frame.
        interpolator.PushFrame(frame0.Srv, srcW, srcH);
        interpolator.PushFrame(frame1.Srv, srcW, srcH);
        interpolator.Interpolate(frame0.Srv, frame1.Srv, midFrame, 0.5f);

        // 2. Upscale the interpolated frame into the 16:10 target using FSR 1.0 (EASU + RCAS).
        var settings = new RenderSettings
        {
            ScalingType = ScalingType.Fsr,
            ScaleMode = ScaleMode.Fit,
            Sharpness = 0.65,
            FrameGen = FrameGenMode.X2,
            ShowFps = true,
        };
        var dest = ScalingMath.ComputeDestRect(srcW, srcH, outW, outH,
            settings.ScalingType, settings.ScaleMode, settings.CustomFactor);
        Assert.Equal(new PixelRect(0, 16, 512, 288), dest);

        gpu.Context.ClearRenderTargetView(output.Rtv, new Color4(0, 0, 0, 1));
        scaler.Render(midFrame.Srv, srcW, srcH, output.Rtv, dest, settings);

        // 3. Composite cached Direct2D HUD onto the D3D11 output texture in BottomRight corner (pure D3D11 blend).
        hud.Draw(gpu, output.Rtv, "60 → 120 FPS (8.3 ms) | FSR 2.00× | FG 2×", HudPosition.BottomRight, outW, outH);

        // 4. Verify letterbox bar at Y=0 is pure black, while scaled motion midpoint (X=22*2+8=52, Y=4+18*2=40) is bright.
        byte[] pixels = Readback(gpu, output.Texture, outW, outH);
        Assert.Equal(0, pixels[0]); // Top letterbox bar stays black

        // y=50 is below the HUD badge (y 16..46) and inside the square (dest y 24..55).
        int midScaledIdx = (206 * outW + 220) * 4;
        Assert.True(pixels[midScaledIdx + 1] > 140,
            $"Expected bright upscaled interpolated object at (220,206), got G={pixels[midScaledIdx + 1]}.");
    }

    [Fact]
    public void CaptureInterop_MinUpdateInterval_SucceedsOnWindows11_24H2Plus()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) || !FutureFrame.Capture.WindowCapture.IsSupported())
            return;

        using var gpu = GpuContext.Create(useWarp: false);
        IntPtr hMon = FutureFrame.Interop.Native.MonitorFromWindow(
            FutureFrame.Interop.Native.GetForegroundWindow(), FutureFrame.Interop.Native.MONITOR_DEFAULTTONEAREST);
        using var d3dDev = FutureFrame.Capture.CaptureInterop.CreateDirect3DDevice(gpu.Device);
        var item = FutureFrame.Capture.CaptureInterop.CreateItemForMonitor(hMon);
        using var pool = Windows.Graphics.Capture.Direct3D11CaptureFramePool.CreateFreeThreaded(
            d3dDev, Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
        using var session = pool.CreateCaptureSession(item);

        bool ok = FutureFrame.Capture.CaptureInterop.TrySetMinUpdateInterval(session, TimeSpan.Zero);
        Assert.True(ok, "IGraphicsCaptureSession5::put_MinUpdateInterval(0) failed on Windows 11 24H2+.");
    }

    [Fact]
    public void MainViewModel_PersistsSettings_And_ManagesCountdownLifecycle()
    {
        string dir = Path.Combine(Path.GetTempPath(), "FutureFrameVmTest_" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "settings.json");
        try
        {
            var store = new SettingsStore(path);
            using (var vm = new MainViewModel(store, Dispatcher.CurrentDispatcher))
            {
                vm.ScalingType = ScalingType.Bicubic;
                vm.ScaleMode = ScaleMode.Custom;
                vm.CustomFactor = 2.25;
                vm.Sharpness = 0.8;
                vm.FrameGen = FrameGenMode.X2;
                vm.FrameGenEngine = FrameGenEngine.HlslFast;
                vm.StartDelaySeconds = 4;
                vm.ApplyRecordedHotkey(new Hotkey(HotkeyModifiers.Ctrl | HotkeyModifiers.Shift, 0x79)); // Ctrl+Shift+F10

                Assert.True(vm.IsCustomScaleMode);
                Assert.True(vm.IsSharpnessApplicable);
                Assert.True(vm.IsFrameGenActive);
                Assert.Equal(80, vm.SharpnessPercent);
                Assert.NotEmpty(vm.SelectedFrameGenEngineDescription);
                Assert.NotEmpty(vm.HardwareEngineBadgeText);

                // Start countdown and immediately cancel via ToggleScaling.
                vm.UseForegroundCountdown = true;
                vm.ToggleScaling();
                Assert.True(vm.IsCountingDown);
                Assert.True(vm.IsBusyOrActive);

                vm.ToggleScaling();
                Assert.False(vm.IsCountingDown);
                Assert.False(vm.IsBusyOrActive);
            }

            // Reload into a fresh ViewModel instance to verify persistence.
            using var reloaded = new MainViewModel(store, Dispatcher.CurrentDispatcher);
            Assert.Equal(ScalingType.Bicubic, reloaded.ScalingType);
            Assert.Equal(ScaleMode.Custom, reloaded.ScaleMode);
            Assert.Equal(2.25, reloaded.CustomFactor);
            Assert.Equal(0.8, reloaded.Sharpness);
            Assert.Equal(FrameGenMode.X2, reloaded.FrameGen);
            Assert.Equal(FrameGenEngine.HlslFast, reloaded.FrameGenEngine);
            Assert.Equal(4, reloaded.StartDelaySeconds);
            Assert.Equal("Ctrl+Shift+F10", reloaded.HotkeyText);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void MainViewModel_CreatesPersistsAndDeletesPerGameProfiles()
    {
        string dir = Path.Combine(Path.GetTempPath(), "FutureFrameVmProfiles_" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "settings.json");
        try
        {
            var store = new SettingsStore(path);
            using (var vm = new MainViewModel(store, Dispatcher.CurrentDispatcher))
            {
                Assert.Single(vm.Profiles); // Default profile only
                Assert.False(vm.IsCustomProfileSelected);

                vm.NewProfileProcess = "EldenRing.exe";
                vm.NewProfileName = "Elden Ring";
                vm.CreateProfile();

                Assert.Equal(2, vm.Profiles.Count);
                Assert.True(vm.IsCustomProfileSelected);
                Assert.Equal("EldenRing", vm.SelectedProfile.ProcessName);

                vm.ScalingType = ScalingType.Nis;
                vm.FrameGen = FrameGenMode.Adaptive;
                vm.AdaptiveTargetFps = 180;
                vm.FrameGenEngine = FrameGenEngine.NvidiaOfa;
                vm.MinimizeToTrayOnClose = true;
                Assert.True(vm.IsAdaptiveFrameGen);
            }

            using (var reloaded = new MainViewModel(store, Dispatcher.CurrentDispatcher))
            {
                Assert.Equal(2, reloaded.Profiles.Count);
                reloaded.SelectedProfile = reloaded.Profiles[1];
                Assert.Equal(ScalingType.Nis, reloaded.ScalingType);
                Assert.Equal(FrameGenMode.Adaptive, reloaded.FrameGen);
                Assert.True(reloaded.IsAdaptiveFrameGen);
                Assert.Equal(180, reloaded.AdaptiveTargetFps);
                Assert.Equal(FrameGenEngine.NvidiaOfa, reloaded.FrameGenEngine);
                Assert.True(reloaded.SelectedProfileAutoScale);

                reloaded.DeleteSelectedProfile();
                Assert.Single(reloaded.Profiles);
                Assert.False(reloaded.IsCustomProfileSelected);
            }
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void HudRenderer_ComputesAllFourCorners_And_ViewModelPersistsHudSettings()
    {
        var tl = HudRenderer.ComputeOrigin(HudPosition.TopLeft, 200f, 32f, 1920, 1080, 16f);
        var tr = HudRenderer.ComputeOrigin(HudPosition.TopRight, 200f, 32f, 1920, 1080, 16f);
        var bl = HudRenderer.ComputeOrigin(HudPosition.BottomLeft, 200f, 32f, 1920, 1080, 16f);
        var br = HudRenderer.ComputeOrigin(HudPosition.BottomRight, 200f, 32f, 1920, 1080, 16f);

        Assert.Equal((16f, 16f), tl);
        Assert.Equal((1704f, 16f), tr);
        Assert.Equal((16f, 1032f), bl);
        Assert.Equal((1704f, 1032f), br);

        string dir = Path.Combine(Path.GetTempPath(), "FutureFrameHudTest_" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "settings.json");
        try
        {
            var store = new SettingsStore(path);
            using (var vm = new MainViewModel(store, Dispatcher.CurrentDispatcher))
            {
                vm.HudPosition = HudPosition.BottomRight;
                vm.ShowFrametime = false;
                Assert.NotEmpty(vm.SelectedScalingDescription);
                Assert.NotEmpty(vm.SelectedFrameGenDescription);
            }

            using (var reloaded = new MainViewModel(store, Dispatcher.CurrentDispatcher))
            {
                Assert.Equal(HudPosition.BottomRight, reloaded.HudPosition);
                Assert.False(reloaded.ShowFrametime);
            }
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    private static unsafe RenderTexture CreateMovingSquare(GpuContext gpu, int w, int h, int squareX)
    {
        byte[] data = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                bool inside = x >= squareX && x < squareX + 40 && y >= 40 && y < 104;
                int i = (y * w + x) * 4;
                data[i] = inside ? (byte)230 : (byte)20;
                data[i + 1] = inside ? (byte)240 : (byte)20;
                data[i + 2] = inside ? (byte)80 : (byte)20;
                data[i + 3] = 255;
            }
        }
        var rt = new RenderTexture(gpu.Device, w, h, Format.B8G8R8A8_UNorm);
        fixed (byte* p = data)
            gpu.Context.UpdateSubresource(rt.Texture, 0, null, (IntPtr)p, (uint)(w * 4), 0);
        return rt;
    }

    private static byte[] Readback(GpuContext gpu, ID3D11Texture2D tex, int w, int h)
    {
        using var staging = gpu.Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            CPUAccessFlags = CpuAccessFlags.Read,
        });
        gpu.Context.CopyResource(staging, tex);
        var map = gpu.Context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            byte[] buf = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                Marshal.Copy(IntPtr.Add(map.DataPointer, (int)(y * map.RowPitch)), buf, y * w * 4, w * 4);
            return buf;
        }
        finally
        {
            gpu.Context.Unmap(staging, 0);
        }
    }
}
