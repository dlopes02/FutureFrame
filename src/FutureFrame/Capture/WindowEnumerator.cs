using System.Diagnostics;
using FutureFrame.Interop;

namespace FutureFrame.Capture;

/// <summary>Snapshot of a top-level desktop window eligible for capture.</summary>
public sealed record WindowTarget(IntPtr Hwnd, string Title, string ProcessName, int Width, int Height)
{
    public string DisplayName => string.IsNullOrWhiteSpace(ProcessName)
        ? $"{Title} ({Width}×{Height})"
        : $"[{ProcessName}] {Title} ({Width}×{Height})";

    public override string ToString() => DisplayName;
}

/// <summary>Finds top-level application/game windows that can be scaled.</summary>
public static class WindowEnumerator
{
    private const uint WS_EX_APPWINDOW = 0x00040000;

    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "FutureFrameOverlay",
    };

    public static IReadOnlyList<WindowTarget> GetCapturableWindows()
    {
        int selfPid = Environment.ProcessId;
        var list = new List<WindowTarget>();

        Native.EnumWindows((hwnd, _) =>
        {
            if (IsEligible(hwnd, selfPid, out var target))
                list.Add(target!);
            return true;
        }, IntPtr.Zero);

        return list
            .OrderBy(w => w.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool TryDescribe(IntPtr hwnd, out WindowTarget? target)
        => IsEligible(hwnd, Environment.ProcessId, out target);

    private static bool IsEligible(IntPtr hwnd, int selfPid, out WindowTarget? target)
    {
        target = null;
        if (hwnd == IntPtr.Zero || !Native.IsWindowVisible(hwnd) || Native.IsCloaked(hwnd))
            return false;

        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == (uint)selfPid)
            return false;

        long exStyle = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        bool isTool = (exStyle & Native.WS_EX_TOOLWINDOW) != 0;
        bool isApp = (exStyle & WS_EX_APPWINDOW) != 0;
        if (isTool && !isApp)
            return false;

        string cls = Native.GetWindowClass(hwnd);
        if (IgnoredClasses.Contains(cls))
            return false;

        string title = Native.GetWindowTitle(hwnd).Trim();
        if (string.IsNullOrEmpty(title))
            return false;

        int w = 0, h = 0;
        if (!Native.IsIconic(hwnd))
        {
            if (!Native.TryGetClientScreenRect(hwnd, out var rect))
                return false;
            if (rect.Width < 64 || rect.Height < 64)
                return false;
            w = rect.Width;
            h = rect.Height;
        }

        string procName = string.Empty;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            procName = proc.ProcessName;
        }
        catch
        {
            // Elevated or exiting process; keep empty process name.
        }

        target = new WindowTarget(hwnd, title, procName, w, h);
        return true;
    }
}
