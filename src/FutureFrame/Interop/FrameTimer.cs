using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FutureFrame.Interop;

/// <summary>
/// Waits with sub-millisecond precision. The timeout of ordinary waits is in whole milliseconds and follows the system
/// timer, whose resolution Windows may lower for hidden windows.
/// </summary>
internal sealed class FrameTimer : WaitHandle
{
    private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 2;
    private const uint TIMER_MODIFY_STATE = 0x0002, SYNCHRONIZE = 0x00100000;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, in long dueTime, int period, IntPtr routine, IntPtr arg, bool resume);

    public FrameTimer()
    {
        var handle = CreateWaitableTimerExW(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_MODIFY_STATE | SYNCHRONIZE);
        if (handle.IsInvalid) // before Windows 10 1803
            handle = CreateWaitableTimerExW(IntPtr.Zero, null, 0, TIMER_MODIFY_STATE | SYNCHRONIZE);
        SafeWaitHandle = handle;
    }

    /// <summary>Signals this handle once after <paramref name="milliseconds"/>.</summary>
    public void Start(double milliseconds)
        => SetWaitableTimer(SafeWaitHandle, -Math.Max(1L, (long)(milliseconds * 10_000)), 0, IntPtr.Zero, IntPtr.Zero, false);
}
