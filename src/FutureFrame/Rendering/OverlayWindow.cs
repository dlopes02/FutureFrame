using System.Runtime.InteropServices;
using FutureFrame.Interop;

namespace FutureFrame.Rendering;

/// <summary>
/// Fullscreen borderless topmost click-through Win32 window that hosts the DXGI swapchain.
/// Excluded from Windows.Graphics.Capture via WDA_EXCLUDEFROMCAPTURE so it never captures itself.
/// </summary>
internal sealed class OverlayWindow : IDisposable
{
    private readonly string _className;
    private readonly IntPtr _hInstance;
    private readonly WndProc _wndProcDelegate;
    private bool _disposed;

    public IntPtr Hwnd { get; private set; }
    public RECT Bounds { get; private set; }

    public OverlayWindow(RECT monitorRect, bool useDirectComposition = true)
    {
        Bounds = monitorRect;
        _hInstance = Native.GetModuleHandle(null);
        _className = "FutureFrameOverlay_" + Guid.NewGuid().ToString("N")[..8];
        _wndProcDelegate = WindowProc;

        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
            hInstance = _hInstance,
            lpszClassName = _className,
        };

        if (Native.RegisterClassEx(ref wc) == 0)
            throw new InvalidOperationException($"RegisterClassEx failed ({Marshal.GetLastWin32Error()}).");

        uint exStyle = Native.WS_EX_TOPMOST
                     | Native.WS_EX_TRANSPARENT
                     | Native.WS_EX_LAYERED
                     | Native.WS_EX_TOOLWINDOW
                     | Native.WS_EX_NOACTIVATE
                     | (useDirectComposition ? Native.WS_EX_NOREDIRECTIONBITMAP : 0u);

        Hwnd = Native.CreateWindowEx(
            exStyle,
            _className,
            "FutureFrame Overlay",
            Native.WS_POPUP,
            monitorRect.Left,
            monitorRect.Top,
            Math.Max(1, monitorRect.Width),
            Math.Max(1, monitorRect.Height),
            IntPtr.Zero,
            IntPtr.Zero,
            _hInstance,
            IntPtr.Zero);

        if (Hwnd == IntPtr.Zero)
        {
            Native.UnregisterClass(_className, _hInstance);
            throw new InvalidOperationException($"CreateWindowEx failed ({Marshal.GetLastWin32Error()}).");
        }

        // Only use SetLayeredWindowAttributes on the legacy fallback path; with DirectComposition +
        // WS_EX_NOREDIRECTIONBITMAP it is unnecessary and would disable Hardware Independent Flip.
        if (!useDirectComposition)
            Native.SetLayeredWindowAttributes(Hwnd, 0, 255, Native.LWA_ALPHA);

        // Prevent Windows.Graphics.Capture from seeing this overlay (avoids hall-of-mirrors feedback).
        Native.SetWindowDisplayAffinity(Hwnd, Native.WDA_EXCLUDEFROMCAPTURE);

        Native.ShowWindow(Hwnd, Native.SW_SHOWNOACTIVATE);
        Native.SetWindowPos(Hwnd, Native.HWND_TOPMOST,
            monitorRect.Left, monitorRect.Top, monitorRect.Width, monitorRect.Height,
            Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    public void ResizeTo(RECT monitorRect)
    {
        if (Hwnd == IntPtr.Zero || (Bounds.Left == monitorRect.Left && Bounds.Top == monitorRect.Top &&
            Bounds.Width == monitorRect.Width && Bounds.Height == monitorRect.Height))
            return;

        Bounds = monitorRect;
        Native.SetWindowPos(Hwnd, Native.HWND_TOPMOST,
            monitorRect.Left, monitorRect.Top, monitorRect.Width, monitorRect.Height,
            Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    public static bool PumpMessages()
    {
        while (Native.PeekMessage(out var msg, IntPtr.Zero, 0, 0, Native.PM_REMOVE))
        {
            if (msg.message == Native.WM_QUIT)
                return false;
            Native.TranslateMessage(ref msg);
            Native.DispatchMessage(ref msg);
        }
        return true;
    }

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        return msg switch
        {
            Native.WM_NCHITTEST => new IntPtr(Native.HTTRANSPARENT),
            Native.WM_MOUSEACTIVATE => new IntPtr(Native.MA_NOACTIVATE),
            _ => Native.DefWindowProc(hwnd, msg, wParam, lParam),
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (Hwnd != IntPtr.Zero)
        {
            Native.ShowWindow(Hwnd, Native.SW_HIDE);
            Native.DestroyWindow(Hwnd);
            Hwnd = IntPtr.Zero;
        }
        Native.UnregisterClass(_className, _hInstance);
    }
}
