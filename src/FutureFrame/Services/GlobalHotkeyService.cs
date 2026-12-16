using System.Windows;
using System.Windows.Interop;
using FutureFrame.Core;
using FutureFrame.Interop;

namespace FutureFrame.Services;

/// <summary>Registers a system-wide hotkey bound to a WPF window's HWND.</summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int HotkeyId = 0x5FF1;
    private IntPtr _hwnd;
    private HwndSource? _source;
    private bool _registered;

    public Hotkey Current { get; private set; }
    public event Action? Pressed;

    public void Attach(Window window)
    {
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
    }

    public bool TryRegister(Hotkey hotkey)
    {
        Unregister();
        if (_hwnd == IntPtr.Zero || !hotkey.IsValid)
            return false;

        uint mods = (uint)hotkey.Modifiers | Hotkey.MOD_NOREPEAT;
        _registered = Native.RegisterHotKey(_hwnd, HotkeyId, mods, hotkey.VirtualKey);
        if (_registered)
            Current = hotkey;
        return _registered;
    }

    public void Unregister()
    {
        if (_registered && _hwnd != IntPtr.Zero)
        {
            Native.UnregisterHotKey(_hwnd, HotkeyId);
            _registered = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            Pressed?.Invoke();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Unregister();
        _source?.RemoveHook(WndProc);
        _source = null;
    }
}
