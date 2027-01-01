using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using FutureFrame.Core;
using FutureFrame.Interop;
using FutureFrame.Services;
using FutureFrame.ViewModels;

namespace FutureFrame;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly GlobalHotkeyService _hotkeyService = new();
    private readonly TrayIconService _tray = new();
    private bool _isExiting;

    /// <summary>Height of a NavItem row plus its margins (Themes/Dark.xaml).</summary>
    private const double NavItemPitch = 48;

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
        Native.UseDarkTitleBar(new WindowInteropHelper(this).Handle, 0x0C, 0x16, 0x15);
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
            _vm.ErrorMessage = Core.Localization.Format("ErrRegisterHotkey", hotkey);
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
            _vm.ErrorMessage = Core.Localization.Get("ErrHotkeyModifierRequired");
            _vm.IsRecordingHotkey = false;
            return;
        }

        var recorded = new Hotkey(mods, (uint)vk);
        if (recorded.IsValid)
            _vm.ApplyRecordedHotkey(recorded);
    }

    private void OnShellSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Everything grows and shrinks with the window, measured against its default client area.
        // Below 0.9 the text would be too small to read, so the layout recomposes instead.
        double scale = Math.Max(0.9, Math.Min(e.NewSize.Width / 1004, e.NewSize.Height / 721));
        if (Math.Abs(scale - 1) < 0.02) scale = 1;
        ShellScale.ScaleX = ShellScale.ScaleY = scale;
        double width = e.NewSize.Width / scale;
        double height = e.NewSize.Height / scale;

        // Below 900px the rail collapses to icons and the stage narrows, so the settings keep their room.
        bool compact = width < 900;
        // On wide windows the stage and its button take a share of the spare width.
        double stage = compact ? 262 : 330 + Math.Clamp((width - 1004) * 0.3, 0, 130);
        RailColumn.Width = new GridLength(compact ? 72 : 190);
        StageColumn.Width = new GridLength(stage);
        Pages.Tag = compact ? "compact" : null;
        BrandName.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        LanguageButtons.Orientation = compact
            ? System.Windows.Controls.Orientation.Vertical
            : System.Windows.Controls.Orientation.Horizontal;
        LanguagePanel.Margin = new Thickness(compact ? 18 : 24, 0, 0, 22);

        // Low windows still have to fit the error strip above the rail and the stage.
        bool low = height < 600;
        Pages.Padding = new Thickness(0, low ? 80 : 104, 0, 0);
        VersionText.Visibility = low ? Visibility.Collapsed : Visibility.Visible;
        DialBox.MaxWidth = low ? 180 : Math.Max(264, stage - 90);
    }

    /// <summary>Slides the menu highlight to the new page and lets its sections rise in one after the other.</summary>
    private void OnPageChanged(object sender, SelectionChangedEventArgs e)
    {
        // The lists inside the pages bubble the same event.
        if (e.OriginalSource != Pages || Pages.SelectedItem is not TabItem page)
            return;

        bool animate = IsLoaded && SystemParameters.ClientAreaAnimation;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        if (Pages.Template.FindName("NavTongue", Pages) is Border tongue)
        {
            double target = Pages.SelectedIndex * NavItemPitch;
            if (tongue.RenderTransform is not TranslateTransform { IsFrozen: false } slide)
                tongue.RenderTransform = slide = new TranslateTransform();
            slide.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(target, TimeSpan.FromMilliseconds(animate ? 300 : 0)) { EasingFunction = ease });
        }

        if (!animate || page.Content is not ScrollViewer { Content: System.Windows.Controls.Panel sections })
            return;

        // Going down the menu the content comes from below, going up it comes from above.
        int previous = e.RemovedItems.Count > 0 ? Pages.Items.IndexOf(e.RemovedItems[0]) : -1;
        double offset = Pages.SelectedIndex > previous ? 24 : -24;
        for (int i = 0; i < sections.Children.Count; i++)
        {
            UIElement section = sections.Children[i];
            TimeSpan start = TimeSpan.FromMilliseconds(Math.Min(i, 8) * 25);
            TimeSpan end = start + TimeSpan.FromMilliseconds(300);

            DoubleAnimationUsingKeyFrames Enter(double from, double to) => new()
            {
                FillBehavior = FillBehavior.Stop,
                KeyFrames =
                {
                    new DiscreteDoubleKeyFrame(from, TimeSpan.Zero),
                    new LinearDoubleKeyFrame(from, start),
                    new EasingDoubleKeyFrame(to, end, ease),
                },
            };

            var rise = new TranslateTransform();
            section.RenderTransform = rise;
            rise.BeginAnimation(TranslateTransform.YProperty, Enter(offset, 0));
            section.BeginAnimation(OpacityProperty, Enter(0, (double)section.GetAnimationBaseValue(OpacityProperty)));
        }
    }

    /// <summary>Ctrl+click can clear a ListBox; these lists always need one option selected.</summary>
    private void OnOptionSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is System.Windows.Controls.ListBox { SelectedItem: null } list && e.RemovedItems.Count > 0)
            list.SelectedItem = e.RemovedItems[0];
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
