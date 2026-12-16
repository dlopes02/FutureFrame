using System.Windows.Threading;
using FutureFrame.Capture;
using FutureFrame.Core;
using FutureFrame.Interop;

namespace FutureFrame.Services;

/// <summary>
/// Watches the active foreground window while idle and automatically starts scaling
/// when a window matches a configured <see cref="GameProfile"/> with AutoScale enabled.
/// </summary>
public sealed class AutoScaleWatcher : IDisposable
{
    private readonly DispatcherTimer _timer;
    private readonly Func<bool> _canTrigger;
    private readonly Func<IEnumerable<GameProfile>> _getProfiles;
    private IntPtr _suppressedHwnd;

    public event Action<WindowTarget, GameProfile>? MatchFound;

    public AutoScaleWatcher(
        Dispatcher dispatcher,
        Func<bool> canTrigger,
        Func<IEnumerable<GameProfile>> getProfiles)
    {
        _canTrigger = canTrigger;
        _getProfiles = getProfiles;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(750), DispatcherPriority.Background, OnTick, dispatcher);
        _timer.Start();
    }

    /// <summary>
    /// Prevents auto-scale from immediately re-triggering for <paramref name="hwnd"/> after the user manually stops it,
    /// until the user focuses a different window and switches back.
    /// </summary>
    public void SuppressUntilFocusLeaves(IntPtr hwnd) => _suppressedHwnd = hwnd;

    private void OnTick(object? sender, EventArgs e)
    {
        IntPtr fg = Native.GetForegroundWindow();
        if (fg != _suppressedHwnd)
            _suppressedHwnd = IntPtr.Zero;

        if (!_canTrigger() || fg == IntPtr.Zero || fg == _suppressedHwnd)
            return;

        if (!WindowEnumerator.TryDescribe(fg, out var target) || target == null)
            return;

        var profile = ProfileMatcher.FindAutoScaleProfile(_getProfiles(), target.ProcessName);
        if (profile != null)
            MatchFound?.Invoke(target, profile);
    }

    public void Dispose() => _timer.Stop();
}
