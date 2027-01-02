using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Threading;
using FutureFrame.Capture;
using FutureFrame.Core;
using FutureFrame.Interop;
using FutureFrame.Rendering;
using FutureFrame.Services;

namespace FutureFrame.ViewModels;

public sealed class OptionItem<T> : INotifyPropertyChanged
{
    private readonly string _labelKey;
    private readonly string? _descriptionKey;

    public T Value { get; }
    public string Label => Localization.Get(_labelKey);
    public string Description => string.IsNullOrEmpty(_descriptionKey) ? string.Empty : Localization.Get(_descriptionKey);

    public event PropertyChangedEventHandler? PropertyChanged;

    public OptionItem(T value, string labelKey, string? descriptionKey = null)
    {
        Value = value;
        _labelKey = labelKey;
        _descriptionKey = descriptionKey;
    }

    public void NotifyLanguageChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Description)));
    }
}

public sealed class RelayCommand(Action execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;
    public void Execute(object? parameter) => execute();
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private enum StatusKind
    {
        Ready,
        CountingDown,
        Active,
        ForegroundInvalid,
        SessionEnded,
    }

    private readonly SettingsStore _store;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _countdownTimer;
    private readonly AutoScaleWatcher _autoScaleWatcher;

    private AppSettings _appSettings;
    private GameProfile _defaultProfile;
    private GameProfile _selectedProfile;
    private ScalingSession? _session;
    private WindowTarget? _selectedWindow;
    private bool _useForegroundCountdown = true;
    private bool _isRecordingHotkey;
    private int _countdownRemaining;
    private StatusKind _statusKind = StatusKind.Ready;
    private string _activeSessionLabel = string.Empty;
    private bool _hasReceivedStats;
    private string _newProfileName = string.Empty;
    private string _newProfileProcess = string.Empty;
    private string _statusTitle = string.Empty;
    private string _statusDetail = string.Empty;
    private string? _errorMessage;
    private string _telemetryText = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<Hotkey>? HotkeyChanged;
    public event Action<bool, string?>? ActiveStateChanged;

    public ObservableCollection<WindowTarget> Windows { get; } = [];
    public ObservableCollection<GameProfile> Profiles { get; } = [];

    public IReadOnlyList<OptionItem<ScalingType>> ScalingTypes { get; } =
    [
        new(ScalingType.Fsr, "ScalingFsrLabel", "ScalingFsrDesc"),
        new(ScalingType.Nis, "ScalingNisLabel", "ScalingNisDesc"),
        new(ScalingType.Integer, "ScalingIntegerLabel", "ScalingIntegerDesc"),
        new(ScalingType.Bicubic, "ScalingBicubicLabel", "ScalingBicubicDesc"),
        new(ScalingType.Bilinear, "ScalingBilinearLabel", "ScalingBilinearDesc"),
        new(ScalingType.Nearest, "ScalingNearestLabel", "ScalingNearestDesc"),
        new(ScalingType.Off, "ScalingOffLabel", "ScalingOffDesc"),
    ];

    public IReadOnlyList<OptionItem<ScaleMode>> ScaleModes { get; } =
    [
        new(ScaleMode.Fit, "ScaleModeFitLabel"),
        new(ScaleMode.Stretch, "ScaleModeStretchLabel"),
        new(ScaleMode.Custom, "ScaleModeCustomLabel"),
    ];

    public IReadOnlyList<OptionItem<FrameGenMode>> FrameGenModes { get; } =
    [
        new(FrameGenMode.Off, "FrameGenOffLabel", "FrameGenOffDesc"),
        new(FrameGenMode.X2, "FrameGenX2Label", "FrameGenX2Desc"),
        new(FrameGenMode.X3, "FrameGenX3Label", "FrameGenX3Desc"),
        new(FrameGenMode.X4, "FrameGenX4Label", "FrameGenX4Desc"),
        new(FrameGenMode.X5, "FrameGenX5Label", "FrameGenX5Desc"),
        new(FrameGenMode.Adaptive, "FrameGenAdaptiveLabel", "FrameGenAdaptiveDesc"),
    ];

    public IReadOnlyList<OptionItem<FrameGenEngine>> FrameGenEngines { get; } =
    [
        new(FrameGenEngine.Auto, "EngineAutoLabel", "EngineAutoDesc"),
        new(FrameGenEngine.NvidiaOfa, "EngineNvidiaOfaLabel", "EngineNvidiaOfaDesc"),
        new(FrameGenEngine.HlslQuality, "EngineHlslQualityLabel", "EngineHlslQualityDesc"),
        new(FrameGenEngine.HlslFast, "EngineHlslFastLabel", "EngineHlslFastDesc"),
    ];

    public bool IsNvidiaOfaAvailable { get; }
    public string HardwareEngineBadgeText => Localization.Get(IsNvidiaOfaAvailable ? "BadgeRtxOfaDetected" : "BadgeHlslUniversal");
    public string HardwareEngineBadgeTooltip => Localization.Get(IsNvidiaOfaAvailable ? "BadgeRtxOfaTooltip" : "BadgeHlslUniversalTooltip");

    public IReadOnlyList<OptionItem<HudPosition>> HudPositions { get; } =
    [
        new(HudPosition.TopLeft, "HudTopLeftLabel"),
        new(HudPosition.TopRight, "HudTopRightLabel"),
        new(HudPosition.BottomLeft, "HudBottomLeftLabel"),
        new(HudPosition.BottomRight, "HudBottomRightLabel"),
    ];

    public RelayCommand RefreshWindowsCommand { get; }
    public RelayCommand ToggleScalingCommand { get; }
    public RelayCommand StartHotkeyRecordCommand { get; }
    public RelayCommand DismissErrorCommand { get; }
    public RelayCommand CreateProfileCommand { get; }
    public RelayCommand FillProfileFromWindowCommand { get; }
    public RelayCommand DeleteProfileCommand { get; }
    public RelayCommand SetPortugueseCommand { get; }
    public RelayCommand SetEnglishCommand { get; }

    public MainViewModel(SettingsStore? store = null, Dispatcher? dispatcher = null)
    {
        _store = store ?? new SettingsStore();
        _dispatcher = dispatcher ?? Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        IsNvidiaOfaAvailable = NvidiaOpticalFlow.IsHardwareAvailable();
        _appSettings = _store.Load();
        Localization.Instance.Language = _appSettings.Language;

        _defaultProfile = new GameProfile
        {
            Id = GameProfile.DefaultId,
            Name = Localization.Get("ProfileDefault"),
            ProcessName = string.Empty,
            AutoScale = false,
            Render = _appSettings.Render,
        };

        Profiles.Add(_defaultProfile);
        foreach (var p in _appSettings.Profiles)
            Profiles.Add(p);
        _selectedProfile = _defaultProfile;

        _statusTitle = Localization.Get("StatusReady");
        _statusDetail = Localization.Get("StatusDetailReady");
        _telemetryText = Localization.Get("TelemetryNoSession");

        _countdownTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, OnCountdownTick, _dispatcher);
        _countdownTimer.Stop();

        RefreshWindowsCommand = new RelayCommand(RefreshWindows);
        ToggleScalingCommand = new RelayCommand(ToggleScaling);
        StartHotkeyRecordCommand = new RelayCommand(() => IsRecordingHotkey = !IsRecordingHotkey);
        DismissErrorCommand = new RelayCommand(() => ErrorMessage = null);
        CreateProfileCommand = new RelayCommand(CreateProfile);
        FillProfileFromWindowCommand = new RelayCommand(FillProfileFromSelectedWindow);
        DeleteProfileCommand = new RelayCommand(DeleteSelectedProfile, () => !_selectedProfile.IsDefault);
        SetPortugueseCommand = new RelayCommand(() => SetLanguage(Localization.Portuguese));
        SetEnglishCommand = new RelayCommand(() => SetLanguage(Localization.English));

        Localization.Instance.LanguageChanged += OnLanguageChanged;

        _autoScaleWatcher = new AutoScaleWatcher(
            _dispatcher,
            canTrigger: () => AutoScaleEnabled && !IsActive && !IsCountingDown,
            getProfiles: () => _appSettings.Profiles);
        _autoScaleWatcher.MatchFound += OnAutoScaleMatch;

        RefreshWindows();
    }

    // ---- Language ----

    public bool IsPortuguese => Localization.Instance.IsPortuguese;
    public bool IsEnglish => Localization.Instance.IsEnglish;

    public void SetLanguage(string language)
    {
        string normalized = Localization.Normalize(language);
        if (_appSettings.Language != normalized)
        {
            _appSettings.Language = normalized;
            SaveSettings();
        }
        Localization.Instance.Language = normalized;
    }

    private void OnLanguageChanged(string _)
    {
        foreach (var item in ScalingTypes) item.NotifyLanguageChanged();
        foreach (var item in ScaleModes) item.NotifyLanguageChanged();
        foreach (var item in FrameGenModes) item.NotifyLanguageChanged();
        foreach (var item in FrameGenEngines) item.NotifyLanguageChanged();
        foreach (var item in HudPositions) item.NotifyLanguageChanged();

        _defaultProfile.Name = Localization.Get("ProfileDefault");
        _defaultProfile.NotifyDisplayChanged();

        ApplyStatusText();

        OnPropertyChanged(nameof(IsPortuguese));
        OnPropertyChanged(nameof(IsEnglish));
        OnPropertyChanged(nameof(ActionButtonText));
        OnPropertyChanged(nameof(HotkeyText));
        OnPropertyChanged(nameof(SelectedScalingDescription));
        OnPropertyChanged(nameof(SelectedFrameGenDescription));
        OnPropertyChanged(nameof(SelectedFrameGenEngineDescription));
        OnPropertyChanged(nameof(HardwareEngineBadgeText));
        OnPropertyChanged(nameof(HardwareEngineBadgeTooltip));
        OnPropertyChanged(nameof(SelectedProfile));
    }

    private void ApplyStatusText()
    {
        switch (_statusKind)
        {
            case StatusKind.Ready:
                StatusTitle = Localization.Get("StatusReady");
                StatusDetail = Localization.Get("StatusDetailReady");
                TelemetryText = Localization.Get("TelemetryNoSession");
                break;
            case StatusKind.CountingDown:
                StatusTitle = Localization.Format("StatusWaitingFocus", _countdownRemaining);
                StatusDetail = Localization.Get("StatusDetailCountingDown");
                break;
            case StatusKind.Active:
                StatusTitle = Localization.Get("StatusActive");
                StatusDetail = _activeSessionLabel;
                if (!_hasReceivedStats)
                    TelemetryText = Localization.Get("TelemetryInitializing");
                break;
            case StatusKind.ForegroundInvalid:
                StatusTitle = Localization.Get("StatusReady");
                StatusDetail = Localization.Get("StatusDetailForegroundInvalid");
                break;
            case StatusKind.SessionEnded:
                StatusTitle = Localization.Get("StatusReady");
                StatusDetail = Localization.Get("StatusDetailSessionEnded");
                TelemetryText = Localization.Get("TelemetryNoSession");
                break;
        }
    }

    // ---- Profiles & Auto-Scale ----

    public GameProfile SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (value == null || ReferenceEquals(_selectedProfile, value)) return;
            _selectedProfile = value;
            _session?.UpdateSettings(_selectedProfile.Render);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCustomProfileSelected));
            OnPropertyChanged(nameof(SelectedProfileAutoScale));
            DeleteProfileCommand.RaiseCanExecuteChanged();
            NotifyAllRenderProperties();
        }
    }

    public bool IsCustomProfileSelected => !_selectedProfile.IsDefault;

    public bool SelectedProfileAutoScale
    {
        get => !_selectedProfile.IsDefault && _selectedProfile.AutoScale;
        set
        {
            if (_selectedProfile.IsDefault || _selectedProfile.AutoScale == value) return;
            _selectedProfile.AutoScale = value;
            SaveSettings();
            OnPropertyChanged();
            RefreshProfilesComboLabels();
        }
    }

    public bool AutoScaleEnabled
    {
        get => _appSettings.AutoScaleEnabled;
        set
        {
            if (_appSettings.AutoScaleEnabled == value) return;
            _appSettings.AutoScaleEnabled = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    public string NewProfileName
    {
        get => _newProfileName;
        set => Set(ref _newProfileName, value);
    }

    public string NewProfileProcess
    {
        get => _newProfileProcess;
        set => Set(ref _newProfileProcess, value);
    }

    private void FillProfileFromSelectedWindow()
    {
        RefreshWindows();
        var w = SelectedWindow ?? Windows.FirstOrDefault();
        if (w == null)
        {
            ErrorMessage = Localization.Get("ErrNoEligibleWindowToFill");
            return;
        }
        NewProfileProcess = GameProfile.NormalizeProcessName(w.ProcessName);
        NewProfileName = string.IsNullOrWhiteSpace(w.ProcessName) ? w.Title : w.ProcessName;
    }

    public void CreateProfile()
    {
        string proc = GameProfile.NormalizeProcessName(NewProfileProcess);
        if (string.IsNullOrWhiteSpace(proc))
        {
            if (SelectedWindow != null && !string.IsNullOrWhiteSpace(SelectedWindow.ProcessName))
            {
                proc = GameProfile.NormalizeProcessName(SelectedWindow.ProcessName);
            }
            else
            {
                ErrorMessage = Localization.Get("ErrSpecifyProcessName");
                return;
            }
        }

        string name = string.IsNullOrWhiteSpace(NewProfileName) ? proc : NewProfileName.Trim();
        var existing = _appSettings.Profiles.FirstOrDefault(p =>
            string.Equals(p.ProcessName, proc, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            SelectedProfile = existing;
            ErrorMessage = Localization.Format("ErrProfileExists", proc);
            return;
        }

        var profile = new GameProfile
        {
            Name = name,
            ProcessName = proc,
            AutoScale = true,
            Render = _selectedProfile.Render with { }, // copy current settings as starting point
        }.Normalize();

        _appSettings.Profiles.Add(profile);
        Profiles.Add(profile);
        SaveSettings();

        NewProfileName = string.Empty;
        NewProfileProcess = string.Empty;
        ErrorMessage = null;
        SelectedProfile = profile;
    }

    public void DeleteSelectedProfile()
    {
        if (_selectedProfile.IsDefault) return;
        var toRemove = _selectedProfile;
        SelectedProfile = _defaultProfile;
        _appSettings.Profiles.Remove(toRemove);
        Profiles.Remove(toRemove);
        SaveSettings();
    }

    private void RefreshProfilesComboLabels()
    {
        var current = _selectedProfile;
        int idx = Profiles.IndexOf(current);
        if (idx > 0)
        {
            Profiles.RemoveAt(idx);
            Profiles.Insert(idx, current);
            _selectedProfile = current;
            OnPropertyChanged(nameof(SelectedProfile));
        }
    }

    private void OnAutoScaleMatch(WindowTarget target, GameProfile profile)
    {
        SelectedProfile = profile;
        StartSessionFor(target.Hwnd, $"[Auto: {profile.Name}] {target.DisplayName}", profile.Render);
    }

    // ---- System Tray options ----

    public bool MinimizeToTrayOnClose
    {
        get => _appSettings.MinimizeToTrayOnClose;
        set
        {
            if (_appSettings.MinimizeToTrayOnClose == value) return;
            _appSettings.MinimizeToTrayOnClose = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    public bool StartMinimized
    {
        get => _appSettings.StartMinimized;
        set
        {
            if (_appSettings.StartMinimized == value) return;
            _appSettings.StartMinimized = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    // ---- Target selection ----

    public bool UseForegroundCountdown
    {
        get => _useForegroundCountdown;
        set
        {
            if (Set(ref _useForegroundCountdown, value))
            {
                OnPropertyChanged(nameof(UseExplicitWindow));
                OnPropertyChanged(nameof(ActionButtonText));
            }
        }
    }

    public bool UseExplicitWindow
    {
        get => !_useForegroundCountdown;
        set => UseForegroundCountdown = !value;
    }

    public WindowTarget? SelectedWindow
    {
        get => _selectedWindow;
        set => Set(ref _selectedWindow, value);
    }

    public int StartDelaySeconds
    {
        get => _appSettings.StartDelaySeconds;
        set
        {
            int clamped = Math.Clamp(value, 0, 15);
            if (_appSettings.StartDelaySeconds == clamped) return;
            _appSettings.StartDelaySeconds = clamped;
            SaveSettings();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ActionButtonText));
        }
    }

    // ---- Scaling settings (bound to SelectedProfile.Render) ----

    public ScalingType ScalingType
    {
        get => _selectedProfile.Render.ScalingType;
        set => UpdateRender(_selectedProfile.Render with { ScalingType = value }, nameof(ScalingType), nameof(IsSharpnessApplicable), nameof(IsCustomScaleMode), nameof(SelectedScalingDescription));
    }

    public string SelectedScalingDescription
        => ScalingTypes.FirstOrDefault(x => x.Value == ScalingType)?.Description ?? string.Empty;

    public ScaleMode ScaleMode
    {
        get => _selectedProfile.Render.ScaleMode;
        set => UpdateRender(_selectedProfile.Render with { ScaleMode = value }, nameof(ScaleMode), nameof(IsCustomScaleMode));
    }

    public bool IsCustomScaleMode => ScaleMode == ScaleMode.Custom && ScalingType != ScalingType.Off;

    public bool IsSharpnessApplicable => ScalingType is ScalingType.Fsr or ScalingType.Nis or ScalingType.Bicubic or ScalingType.Bilinear;

    public double CustomFactor
    {
        get => _selectedProfile.Render.CustomFactor;
        set => UpdateRender(_selectedProfile.Render with { CustomFactor = Math.Round(Math.Clamp(value, 1.0, 4.0), 2) });
    }

    public double Sharpness
    {
        get => _selectedProfile.Render.Sharpness;
        set => UpdateRender(_selectedProfile.Render with { Sharpness = Math.Round(Math.Clamp(value, 0.0, 1.0), 2) }, nameof(Sharpness), nameof(SharpnessPercent));
    }

    public int SharpnessPercent => (int)Math.Round(Sharpness * 100);

    // ---- Frame Generation ----

    public FrameGenMode FrameGen
    {
        get => _selectedProfile.Render.FrameGen;
        set => UpdateRender(_selectedProfile.Render with { FrameGen = value }, nameof(FrameGen), nameof(IsFrameGenActive), nameof(IsAdaptiveFrameGen), nameof(SelectedFrameGenDescription), nameof(ShowNvidiaOfaFallbackWarning));
    }

    public bool IsFrameGenActive => FrameGen != FrameGenMode.Off;

    public bool IsAdaptiveFrameGen => FrameGen == FrameGenMode.Adaptive;

    public int AdaptiveTargetFps
    {
        get => _selectedProfile.Render.AdaptiveTargetFps;
        set => UpdateRender(_selectedProfile.Render with
        {
            AdaptiveTargetFps = Math.Clamp(value, RenderSettings.MinAdaptiveTargetFps, RenderSettings.MaxAdaptiveTargetFps),
        });
    }

    public string SelectedFrameGenDescription
        => FrameGenModes.FirstOrDefault(x => x.Value == FrameGen)?.Description ?? string.Empty;

    public FrameGenEngine FrameGenEngine
    {
        get => _selectedProfile.Render.FrameGenEngine;
        set => UpdateRender(_selectedProfile.Render with { FrameGenEngine = value }, nameof(FrameGenEngine), nameof(SelectedFrameGenEngineDescription), nameof(ShowNvidiaOfaFallbackWarning));
    }

    public string SelectedFrameGenEngineDescription
        => FrameGenEngines.FirstOrDefault(x => x.Value == FrameGenEngine)?.Description ?? string.Empty;

    public bool ShowNvidiaOfaFallbackWarning
        => IsFrameGenActive && FrameGenEngine == FrameGenEngine.NvidiaOfa && !IsNvidiaOfaAvailable;

    // ---- Output & Cursor options ----

    public bool VSync
    {
        get => _selectedProfile.Render.VSync;
        set => UpdateRender(_selectedProfile.Render with { VSync = value });
    }

    public bool ShowFps
    {
        get => _selectedProfile.Render.ShowFps;
        set => UpdateRender(_selectedProfile.Render with { ShowFps = value });
    }

    public bool ShowFrametime
    {
        get => _selectedProfile.Render.ShowFrametime;
        set => UpdateRender(_selectedProfile.Render with { ShowFrametime = value });
    }

    public HudPosition HudPosition
    {
        get => _selectedProfile.Render.HudPosition;
        set => UpdateRender(_selectedProfile.Render with { HudPosition = value });
    }

    public bool CaptureCursor
    {
        get => _selectedProfile.Render.CaptureCursor;
        set => UpdateRender(_selectedProfile.Render with { CaptureCursor = value });
    }

    public bool ClipCursor
    {
        get => _selectedProfile.Render.ClipCursor;
        set => UpdateRender(_selectedProfile.Render with { ClipCursor = value });
    }

    public bool HideSystemCursor
    {
        get => _selectedProfile.Render.HideSystemCursor;
        set => UpdateRender(_selectedProfile.Render with { HideSystemCursor = value });
    }

    // ---- Hotkey ----

    public string HotkeyText => IsRecordingHotkey ? Localization.Get("HotkeyRecording") : _appSettings.Hotkey;

    public bool IsRecordingHotkey
    {
        get => _isRecordingHotkey;
        set
        {
            if (Set(ref _isRecordingHotkey, value))
                OnPropertyChanged(nameof(HotkeyText));
        }
    }

    public void ApplyRecordedHotkey(Hotkey hotkey)
    {
        IsRecordingHotkey = false;
        if (!hotkey.IsValid) return;

        _appSettings.Hotkey = hotkey.ToString();
        SaveSettings();
        OnPropertyChanged(nameof(HotkeyText));
        HotkeyChanged?.Invoke(hotkey);
    }

    public Hotkey GetConfiguredHotkey()
        => Hotkey.TryParse(_appSettings.Hotkey, out var hk) ? hk : Hotkey.Default;

    // ---- Session & Status ----

    public bool IsActive => _session is { IsRunning: true };
    public bool IsCountingDown => _countdownTimer.IsEnabled;
    public bool IsBusyOrActive => IsActive || IsCountingDown;

    public string ActionButtonText
    {
        get
        {
            if (IsActive) return Localization.Get("ActionStop");
            if (IsCountingDown) return Localization.Format("ActionCancelCountdown", _countdownRemaining);
            return UseForegroundCountdown && StartDelaySeconds > 0
                ? Localization.Format("ActionScaleIn", StartDelaySeconds)
                : Localization.Get("ActionScaleNow");
        }
    }

    public string StatusTitle
    {
        get => _statusTitle;
        private set => Set(ref _statusTitle, value);
    }

    public string StatusDetail
    {
        get => _statusDetail;
        private set => Set(ref _statusDetail, value);
    }

    public string TelemetryText
    {
        get => _telemetryText;
        private set => Set(ref _telemetryText, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        set
        {
            if (Set(ref _errorMessage, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(_errorMessage);

    public void RefreshWindows()
    {
        IntPtr prevHwnd = _selectedWindow?.Hwnd ?? IntPtr.Zero;
        var found = WindowEnumerator.GetCapturableWindows();
        Windows.Clear();
        foreach (var w in found)
            Windows.Add(w);

        SelectedWindow = Windows.FirstOrDefault(w => w.Hwnd == prevHwnd) ?? Windows.FirstOrDefault();
    }

    public void HandleGlobalHotkey()
    {
        if (IsActive || IsCountingDown)
        {
            StopScaling(suppressAutoScale: true);
            return;
        }

        // When invoked via global hotkey inside a game, grab the current foreground window immediately
        // and apply its matching profile if one exists!
        IntPtr fg = Native.GetForegroundWindow();
        if (WindowEnumerator.TryDescribe(fg, out var target) && target != null)
        {
            var matched = _appSettings.Profiles.FirstOrDefault(p =>
                string.Equals(p.ProcessName, GameProfile.NormalizeProcessName(target.ProcessName), StringComparison.OrdinalIgnoreCase));
            if (matched != null) SelectedProfile = matched;
            StartSessionFor(target.Hwnd, target.DisplayName, _selectedProfile.Render);
        }
        else if (!UseForegroundCountdown && SelectedWindow != null)
        {
            StartSessionFor(SelectedWindow.Hwnd, SelectedWindow.DisplayName, _selectedProfile.Render);
        }
        else
        {
            ErrorMessage = Localization.Get("ErrNoForegroundWindow");
        }
    }

    public void ToggleScaling()
    {
        if (IsActive || IsCountingDown)
        {
            StopScaling(suppressAutoScale: true);
            return;
        }

        ErrorMessage = null;

        if (!UseForegroundCountdown)
        {
            if (SelectedWindow == null)
            {
                ErrorMessage = Localization.Get("ErrSelectWindowOrFocusMode");
                return;
            }
            StartSessionFor(SelectedWindow.Hwnd, SelectedWindow.DisplayName, _selectedProfile.Render);
            return;
        }

        if (StartDelaySeconds <= 0)
        {
            CaptureCurrentForeground();
            return;
        }

        _countdownRemaining = StartDelaySeconds;
        _countdownTimer.Start();
        _statusKind = StatusKind.CountingDown;
        ApplyStatusText();
        NotifyStateChanged();
    }

    private void OnCountdownTick(object? sender, EventArgs e)
    {
        _countdownRemaining--;
        if (_countdownRemaining > 0)
        {
            StatusTitle = Localization.Format("StatusWaitingFocus", _countdownRemaining);
            OnPropertyChanged(nameof(ActionButtonText));
            return;
        }

        _countdownTimer.Stop();
        NotifyStateChanged();
        CaptureCurrentForeground();
    }

    private void CaptureCurrentForeground()
    {
        IntPtr fg = Native.GetForegroundWindow();
        if (WindowEnumerator.TryDescribe(fg, out var target) && target != null)
        {
            StartSessionFor(target.Hwnd, target.DisplayName, _selectedProfile.Render);
        }
        else
        {
            _statusKind = StatusKind.ForegroundInvalid;
            ApplyStatusText();
            ErrorMessage = Localization.Get("ErrNoValidForegroundAfterCountdown");
            NotifyStateChanged();
        }
    }

    private void StartSessionFor(IntPtr hwnd, string label, RenderSettings render)
    {
        StopScaling(suppressAutoScale: false);
        ErrorMessage = null;

        _session = new ScalingSession(hwnd, render);
        _session.StatsUpdated += OnStatsUpdated;
        _session.SessionEnded += OnSessionEnded;

        _hasReceivedStats = false;
        _activeSessionLabel = label;
        _statusKind = StatusKind.Active;
        ApplyStatusText();
        NotifyStateChanged();
        ActiveStateChanged?.Invoke(true, label);
    }

    public void StopScaling(bool suppressAutoScale = false)
    {
        if (_countdownTimer.IsEnabled)
            _countdownTimer.Stop();

        var existing = Interlocked.Exchange(ref _session, null);
        if (existing != null)
        {
            if (suppressAutoScale)
                _autoScaleWatcher.SuppressUntilFocusLeaves(existing.TargetHwnd);
            existing.StatsUpdated -= OnStatsUpdated;
            existing.SessionEnded -= OnSessionEnded;
            existing.Dispose();
        }

        _hasReceivedStats = false;
        _activeSessionLabel = string.Empty;
        _statusKind = StatusKind.Ready;
        ApplyStatusText();
        NotifyStateChanged();
        ActiveStateChanged?.Invoke(false, null);
    }

    private void OnStatsUpdated(SessionStats stats)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (!IsActive) return;
            _hasReceivedStats = true;
            string ft = ShowFrametime && stats.FrametimeMs > 0 ? $" ({stats.FrametimeMs:0.0} ms)" : string.Empty;
            string engineTag = string.IsNullOrWhiteSpace(stats.EngineLabel) ? string.Empty : $" {stats.EngineLabel}";
            if (stats.FrameGen == FrameGenMode.Adaptive)
            {
                TelemetryText = $"{stats.CaptureFps:0} → {stats.OutputFps:0} FPS{ft}  •  {stats.SourceWidth}×{stats.SourceHeight} → {stats.OutputWidth}×{stats.OutputHeight} ({stats.ScaleFactor:0.00}×)  •  FG →{stats.AdaptiveTargetFps}{engineTag}";
            }
            else
            {
                int mult = stats.FrameGen.Multiplier();
                TelemetryText = mult > 1
                    ? $"{stats.CaptureFps:0} → {stats.OutputFps:0} FPS{ft}  •  {stats.SourceWidth}×{stats.SourceHeight} → {stats.OutputWidth}×{stats.OutputHeight} ({stats.ScaleFactor:0.00}×)  •  FG {mult}×{engineTag}"
                    : $"{stats.CaptureFps:0} → {stats.OutputFps:0} FPS{ft}  •  {stats.SourceWidth}×{stats.SourceHeight} → {stats.OutputWidth}×{stats.OutputHeight} ({stats.ScaleFactor:0.00}×)";
            }
        });
    }

    private void OnSessionEnded(string? error)
    {
        _dispatcher.BeginInvoke(() =>
        {
            var existing = Interlocked.Exchange(ref _session, null);
            existing?.Dispose();

            if (!string.IsNullOrWhiteSpace(error))
                ErrorMessage = error;

            _hasReceivedStats = false;
            _activeSessionLabel = string.Empty;
            _statusKind = StatusKind.SessionEnded;
            ApplyStatusText();
            NotifyStateChanged();
            ActiveStateChanged?.Invoke(false, null);
        });
    }

    private void UpdateRender(RenderSettings updated, [CallerMemberName] string? prop = null, params string[] extraProps)
    {
        _selectedProfile.Render = updated;
        if (_selectedProfile.IsDefault)
            _appSettings.Render = updated;

        _session?.UpdateSettings(updated);
        SaveSettings();
        if (prop != null) OnPropertyChanged(prop);
        foreach (var p in extraProps) OnPropertyChanged(p);
    }

    private void NotifyAllRenderProperties()
    {
        OnPropertyChanged(nameof(ScalingType));
        OnPropertyChanged(nameof(SelectedScalingDescription));
        OnPropertyChanged(nameof(ScaleMode));
        OnPropertyChanged(nameof(IsCustomScaleMode));
        OnPropertyChanged(nameof(IsSharpnessApplicable));
        OnPropertyChanged(nameof(CustomFactor));
        OnPropertyChanged(nameof(Sharpness));
        OnPropertyChanged(nameof(SharpnessPercent));
        OnPropertyChanged(nameof(FrameGen));
        OnPropertyChanged(nameof(IsFrameGenActive));
        OnPropertyChanged(nameof(IsAdaptiveFrameGen));
        OnPropertyChanged(nameof(AdaptiveTargetFps));
        OnPropertyChanged(nameof(SelectedFrameGenDescription));
        OnPropertyChanged(nameof(FrameGenEngine));
        OnPropertyChanged(nameof(SelectedFrameGenEngineDescription));
        OnPropertyChanged(nameof(ShowNvidiaOfaFallbackWarning));
        OnPropertyChanged(nameof(VSync));
        OnPropertyChanged(nameof(ShowFps));
        OnPropertyChanged(nameof(ShowFrametime));
        OnPropertyChanged(nameof(HudPosition));
        OnPropertyChanged(nameof(CaptureCursor));
        OnPropertyChanged(nameof(ClipCursor));
        OnPropertyChanged(nameof(HideSystemCursor));
    }

    private void SaveSettings()
    {
        try { _store.Save(_appSettings); }
        catch { /* ignore transient I/O errors */ }
    }

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsCountingDown));
        OnPropertyChanged(nameof(IsBusyOrActive));
        OnPropertyChanged(nameof(ActionButtonText));
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void Dispose()
    {
        Localization.Instance.LanguageChanged -= OnLanguageChanged;
        _autoScaleWatcher.Dispose();
        _countdownTimer.Stop();
        var s = Interlocked.Exchange(ref _session, null);
        s?.Dispose();
    }
}
