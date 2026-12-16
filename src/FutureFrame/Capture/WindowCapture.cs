using FutureFrame.Interop;
using Vortice.Direct3D11;
using Windows.Foundation.Metadata;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace FutureFrame.Capture;

/// <summary>
/// Captures a single window with Windows.Graphics.Capture. Frames are pulled by the render thread
/// (<see cref="TryGetLatestFrame"/>) so all D3D11 work happens on one thread.
/// </summary>
public sealed class WindowCapture : IDisposable
{
    private const DirectXPixelFormat PixelFormat = DirectXPixelFormat.B8G8R8A8UIntNormalized;
    private const int BufferCount = 3;

    private readonly IDirect3DDevice _device;
    private readonly GraphicsCaptureItem _item;
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;
    private SizeInt32 _poolSize;
    private bool _recreatePending;
    private volatile bool _closed;

    public IntPtr Hwnd { get; }
    public bool IsMonitorCapture { get; }
    internal RECT MonitorBounds { get; }

    /// <summary>Signalled whenever a new frame is available.</summary>
    public AutoResetEvent FrameEvent { get; } = new(false);

    /// <summary>True when the captured item was closed (e.g. the window was destroyed).</summary>
    public bool IsClosed => _closed;

    public static bool IsSupported()
    {
        try { return GraphicsCaptureSession.IsSupported(); }
        catch { return false; }
    }

    public WindowCapture(ID3D11Device device, IntPtr hwnd, bool captureCursor, bool preferMonitorCapture = true)
    {
        Hwnd = hwnd;
        _device = CaptureInterop.CreateDirect3DDevice(device);

        GraphicsCaptureItem? item = null;
        if (preferMonitorCapture)
        {
            try
            {
                IntPtr hMon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
                if (hMon != IntPtr.Zero)
                {
                    item = CaptureInterop.CreateItemForMonitor(hMon);
                    IsMonitorCapture = true;
                    MonitorBounds = Native.GetMonitorRect(hwnd);
                }
            }
            catch
            {
                item = null;
                IsMonitorCapture = false;
            }
        }

        _item = item ?? CaptureInterop.CreateItemForWindow(hwnd);
        _item.Closed += (_, _) => { _closed = true; FrameEvent.Set(); };
        _poolSize = _item.Size;

        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_device, PixelFormat, BufferCount, _poolSize);
        _pool.FrameArrived += (_, _) => FrameEvent.Set();

        _session = _pool.CreateCaptureSession(_item);
        SetCursorCapture(captureCursor);
        TryDisableBorder(_session);
        TryUncapCaptureRate(_session);
        _session.StartCapture();
    }

    public void SetCursorCapture(bool enabled)
    {
        try { _session.IsCursorCaptureEnabled = enabled; }
        catch { /* not available before Windows 10 2004 */ }
    }

    private static void TryDisableBorder(GraphicsCaptureSession session)
    {
        // Windows 11+: hide the yellow capture border.
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
                return;
            if (!ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired"))
                return;
            try
            {
                GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless).AsTask().Wait(1000);
            }
            catch { /* unpackaged apps are usually allowed anyway */ }
            session.IsBorderRequired = false;
        }
        catch { }
    }

    private static void TryUncapCaptureRate(GraphicsCaptureSession session)
    {
        // Windows 11 24H2+: ensure WGC delivers frames at the game/video's true refresh rate instead of throttling.
        try
        {
            var prop = typeof(GraphicsCaptureSession).GetProperty("MinUpdateInterval");
            if (prop != null && prop.CanWrite)
                prop.SetValue(session, TimeSpan.Zero);
        }
        catch { }
    }

    /// <summary>
    /// Returns the most recent frame (older queued frames are dropped) or null. The caller must dispose it.
    /// </summary>
    public Direct3D11CaptureFrame? TryGetLatestFrame()
    {
        if (_recreatePending)
        {
            _recreatePending = false;
            _pool.Recreate(_device, PixelFormat, BufferCount, _poolSize);
        }

        Direct3D11CaptureFrame? latest = null;
        while (_pool.TryGetNextFrame() is { } frame)
        {
            latest?.Dispose();
            latest = frame;
        }

        if (latest != null)
        {
            var size = latest.ContentSize;
            if (size.Width > 0 && size.Height > 0 && (size.Width != _poolSize.Width || size.Height != _poolSize.Height))
            {
                _poolSize = size;
                _recreatePending = true; // recreate once this frame is released
            }
        }
        return latest;
    }

    public static ID3D11Texture2D GetTexture(Direct3D11CaptureFrame frame) => CaptureInterop.GetTexture(frame.Surface);

    /// <summary>
    /// Region of the captured frame that contains the window's client area (strips title bar/borders,
    /// or crops the target window out of a full-monitor capture).
    /// </summary>
    public (int X, int Y, int Width, int Height) GetClientCrop(int frameWidth, int frameHeight)
    {
        if (IsMonitorCapture)
        {
            if (Native.TryGetClientScreenRect(Hwnd, out var client))
            {
                int x = Math.Clamp(client.Left - MonitorBounds.Left, 0, Math.Max(0, frameWidth - 1));
                int y = Math.Clamp(client.Top - MonitorBounds.Top, 0, Math.Max(0, frameHeight - 1));
                int w = Math.Min(client.Width, frameWidth - x);
                int h = Math.Min(client.Height, frameHeight - y);
                if (w > 0 && h > 0) return (x, y, w, h);
            }
            return (0, 0, frameWidth, frameHeight);
        }

        return GetClientCrop(Hwnd, frameWidth, frameHeight);
    }

    /// <summary>
    /// Region of a window-captured frame that contains the window's client area.
    /// </summary>
    public static (int X, int Y, int Width, int Height) GetClientCrop(IntPtr hwnd, int frameWidth, int frameHeight)
    {
        if (Native.TryGetClientScreenRect(hwnd, out var client) && Native.TryGetFrameBounds(hwnd, out var bounds))
        {
            int x = Math.Clamp(client.Left - bounds.Left, 0, Math.Max(0, frameWidth - 1));
            int y = Math.Clamp(client.Top - bounds.Top, 0, Math.Max(0, frameHeight - 1));
            int w = Math.Min(client.Width, frameWidth - x);
            int h = Math.Min(client.Height, frameHeight - y);
            if (w > 0 && h > 0) return (x, y, w, h);
        }
        return (0, 0, frameWidth, frameHeight);
    }

    public void Dispose()
    {
        try { _session.Dispose(); } catch { }
        try { _pool.Dispose(); } catch { }
        try { _device.Dispose(); } catch { }
        FrameEvent.Dispose();
    }
}
