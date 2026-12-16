using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FutureFrame.Core;
using FutureFrame.Services;
using FutureFrame.ViewModels;

namespace FutureFrame;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly GlobalHotkeyService _hotkeyService = new();
    private readonly TrayIconService _tray = new();
    private bool _isExiting;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;

        _tray.OpenRequested += () => Dispatcher.BeginInvoke(RestoreFromTray);
        _tray.ToggleScalingRequested += () => Dispatcher.BeginInvoke(_vm.HandleGlobalHotkey);
        _tray.ExitRequested += () => Dispatcher.BeginInvoke(ExitApplication);
        _vm.ActiveStateChanged += (active, label) => Dispatcher.BeginInvoke(() => _tray.UpdateState(active, label));

        SourceInitialized += OnSourceInitialized;
        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hotkeyService.Attach(this);
        _hotkeyService.Pressed += _vm.HandleGlobalHotkey;
        _vm.HotkeyChanged += RegisterHotkeyOrNotify;
        RegisterHotkeyOrNotify(_vm.GetConfiguredHotkey());
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (_vm.StartMinimized)
            Hide();
    }

    private void RestoreFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void ExitApplication()
    {
        _isExiting = true;
        Close();
    }

    private void RegisterHotkeyOrNotify(Hotkey hotkey)
    {
        if (!_hotkeyService.TryRegister(hotkey))
        {
            _vm.ErrorMessage = $"Não foi possível registar o atalho global '{hotkey}' (pode estar em uso por outra aplicação). Escolhe outra combinação.";
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_vm.IsRecordingHotkey)
            return;

        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            _vm.IsRecordingHotkey = false;
            return;
        }

        // Ignore bare modifier presses until a real key is pressed alongside them.
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        var mods = HotkeyModifiers.None;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mods |= HotkeyModifiers.Ctrl;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) mods |= HotkeyModifiers.Alt;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mods |= HotkeyModifiers.Shift;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) mods |= HotkeyModifiers.Win;

        // Require at least one modifier unless it is a function key (F1..F24).
        int vk = KeyInterop.VirtualKeyFromKey(key);
        bool isFunctionKey = vk is >= 0x70 and <= 0x87;
        if (mods == HotkeyModifiers.None && !isFunctionKey)
        {
            _vm.ErrorMessage = "Usa pelo menos uma tecla modificadora (Ctrl, Alt ou Shift) ou uma tecla F1–F12.";
            _vm.IsRecordingHotkey = false;
            return;
        }

        var recorded = new Hotkey(mods, (uint)vk);
        if (recorded.IsValid)
            _vm.ApplyRecordedHotkey(recorded);
    }

    private void OnContentScrollSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Responsive layout: switch seamlessly between 2 columns (>= 740px) and 1 stacked column (< 740px).
        bool narrow = e.NewSize.Width < 740;
        if (narrow)
        {
            ColGap.Width = new GridLength(0);
            ColRight.Width = new GridLength(0);
            Grid.SetColumn(RightPanel, 0);
            Grid.SetRow(RightPanel, 1);
        }
        else
        {
            ColGap.Width = new GridLength(14);
            ColRight.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(RightPanel, 2);
            Grid.SetRow(RightPanel, 0);
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!_isExiting && _vm.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            _tray.ShowMinimizedHintOnce();
            return;
        }

        _tray.Dispose();
        _hotkeyService.Dispose();
        _vm.Dispose();
        CursorGuard.RestoreAll();
    }
}
