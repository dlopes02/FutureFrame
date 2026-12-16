using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using FutureFrame.Capture;
using FutureFrame.Core;
using FutureFrame.Interop;
using FutureFrame.Services;

namespace FutureFrame.ViewModels;

public sealed record OptionItem<T>(T Value, string Label, string Description = "");

public sealed class RelayCommand(Action execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;
    public void Execute(object? parameter) => execute();
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly SettingsStore _store;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _countdownTimer;

    private AppSettings _appSettings;
    private ScalingSession? _session;
    private WindowTarget? _selectedWindow;
    private bool _useForegroundCountdown = true;
    private bool _isRecordingHotkey;
    private int _countdownRemaining;
    private string _statusTitle = "Pronto";
    private string _statusDetail = "Seleciona uma janela ou usa o atalho global dentro do jogo em modo janela.";
    private string? _errorMessage;
    private string _telemetryText = "Sem sessão ativa";

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<Hotkey>? HotkeyChanged;

    public ObservableCollection<WindowTarget> Windows { get; } = [];

    public IReadOnlyList<OptionItem<ScalingType>> ScalingTypes { get; } =
    [
        new(ScalingType.Fsr, "AMD FSR 1.0 (EASU + RCAS)", "Upscaling espacial adaptativo a arestas com nitidez RCAS"),
        new(ScalingType.Nis, "NVIDIA Image Scaling (NIS)", "Upscaler direcional de 6 taps com nitidez adaptativa (até 2×; acima disso usa FSR)"),
        new(ScalingType.Bicubic, "Bicubic (Catmull-Rom)", "Interpolação suave de 9 amostras com boa definição"),
        new(ScalingType.Bilinear, "Bilinear", "Filtragem linear rápida e leve"),
        new(ScalingType.Integer, "Integer (Pixel-Perfect)", "Múltiplo inteiro exato — ideal para pixel art e retro"),
        new(ScalingType.Nearest, "Nearest Neighbour", "Vizinho mais próximo sem filtragem"),
        new(ScalingType.Off, "Desativado (1:1 centrado)", "Sem reescalonamento — útil apenas com geração de frames"),
    ];

    public IReadOnlyList<OptionItem<ScaleMode>> ScaleModes { get; } =
    [
        new(ScaleMode.Fit, "Ajustar (Manter proporção)"),
        new(ScaleMode.Stretch, "Esticar (Ecrã inteiro)"),
        new(ScaleMode.Custom, "Fator personalizado"),
    ];

    public IReadOnlyList<OptionItem<FrameGenMode>> FrameGenModes { get; } =
    [
        new(FrameGenMode.Off, "Desativado"),
        new(FrameGenMode.X2, "2× Optical Flow (Experimental)"),
    ];

    public RelayCommand RefreshWindowsCommand { get; }
    public RelayCommand ToggleScalingCommand { get; }
    public RelayCommand StartHotkeyRecordCommand { get; }
    public RelayCommand DismissErrorCommand { get; }

    public MainViewModel(SettingsStore? store = null, Dispatcher? dispatcher = null)
    {
        _store = store ?? new SettingsStore();
        _dispatcher = dispatcher ?? Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _appSettings = _store.Load();

        _countdownTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, OnCountdownTick, _dispatcher);
        _countdownTimer.Stop();

        RefreshWindowsCommand = new RelayCommand(RefreshWindows);
        ToggleScalingCommand = new RelayCommand(ToggleScaling);
        StartHotkeyRecordCommand = new RelayCommand(() => IsRecordingHotkey = !IsRecordingHotkey);
        DismissErrorCommand = new RelayCommand(() => ErrorMessage = null);

        RefreshWindows();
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

    // ---- Scaling settings ----

    public ScalingType ScalingType
    {
        get => _appSettings.Render.ScalingType;
        set => UpdateRender(_appSettings.Render with { ScalingType = value }, nameof(ScalingType), nameof(IsSharpnessApplicable), nameof(IsCustomScaleMode));
    }

    public ScaleMode ScaleMode
    {
        get => _appSettings.Render.ScaleMode;
        set => UpdateRender(_appSettings.Render with { ScaleMode = value }, nameof(ScaleMode), nameof(IsCustomScaleMode));
    }

    public bool IsCustomScaleMode => ScaleMode == ScaleMode.Custom && ScalingType != ScalingType.Off;

    public bool IsSharpnessApplicable => ScalingType is ScalingType.Fsr or ScalingType.Nis or ScalingType.Bicubic or ScalingType.Bilinear;

    public double CustomFactor
    {
        get => _appSettings.Render.CustomFactor;
        set => UpdateRender(_appSettings.Render with { CustomFactor = Math.Round(Math.Clamp(value, 1.0, 4.0), 2) });
    }

    public double Sharpness
    {
        get => _appSettings.Render.Sharpness;
        set => UpdateRender(_appSettings.Render with { Sharpness = Math.Round(Math.Clamp(value, 0.0, 1.0), 2) }, nameof(Sharpness), nameof(SharpnessPercent));
    }

    public int SharpnessPercent => (int)Math.Round(Sharpness * 100);

    // ---- Frame Generation ----

    public FrameGenMode FrameGen
    {
        get => _appSettings.Render.FrameGen;
        set => UpdateRender(_appSettings.Render with { FrameGen = value }, nameof(FrameGen), nameof(IsFrameGenActive));
    }

    public bool IsFrameGenActive => FrameGen != FrameGenMode.Off;

    // ---- Output & Cursor options ----

    public bool VSync
    {
        get => _appSettings.Render.VSync;
        set => UpdateRender(_appSettings.Render with { VSync = value });
    }

    public bool ShowFps
    {
        get => _appSettings.Render.ShowFps;
        set => UpdateRender(_appSettings.Render with { ShowFps = value });
    }

    public bool CaptureCursor
    {
        get => _appSettings.Render.CaptureCursor;
        set => UpdateRender(_appSettings.Render with { CaptureCursor = value });
    }

    public bool ClipCursor
    {
        get => _appSettings.Render.ClipCursor;
        set => UpdateRender(_appSettings.Render with { ClipCursor = value });
    }

    public bool HideSystemCursor
    {
        get => _appSettings.Render.HideSystemCursor;
        set => UpdateRender(_appSettings.Render with { HideSystemCursor = value });
    }

    // ---- Hotkey ----

    public string HotkeyText => IsRecordingHotkey ? "Prime combinação... (Esc cancela)" : _appSettings.Hotkey;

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
            if (IsActive) return "Parar Escalonamento";
            if (IsCountingDown) return $"Cancelar ({_countdownRemaining}s)...";
            return UseForegroundCountdown && StartDelaySeconds > 0
                ? $"Escalar em {StartDelaySeconds}s"
                : "Escalar Agora";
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
            StopScaling();
            return;
        }

        // When invoked via global hotkey inside a game, grab the current foreground window immediately!
        IntPtr fg = Native.GetForegroundWindow();
        if (WindowEnumerator.TryDescribe(fg, out var target) && target != null)
        {
            StartSessionFor(target.Hwnd, target.DisplayName);
        }
        else if (!UseForegroundCountdown && SelectedWindow != null)
        {
            StartSessionFor(SelectedWindow.Hwnd, SelectedWindow.DisplayName);
        }
        else
        {
            ErrorMessage = "Nenhuma janela elegível em primeiro plano para escalar. Coloca o jogo em modo janela em foco e prime o atalho.";
        }
    }

    public void ToggleScaling()
    {
        if (IsActive || IsCountingDown)
        {
            StopScaling();
            return;
        }

        ErrorMessage = null;

        if (!UseForegroundCountdown)
        {
            if (SelectedWindow == null)
            {
                ErrorMessage = "Seleciona uma janela da lista ou ativa o modo de janela em foco.";
                return;
            }
            StartSessionFor(SelectedWindow.Hwnd, SelectedWindow.DisplayName);
            return;
        }

        if (StartDelaySeconds <= 0)
        {
            CaptureCurrentForeground();
            return;
        }

        _countdownRemaining = StartDelaySeconds;
        _countdownTimer.Start();
        StatusTitle = $"A aguardar foco ({_countdownRemaining}s)...";
        StatusDetail = "Alterna agora para a janela do jogo que queres escalar.";
        NotifyStateChanged();
    }

    private void OnCountdownTick(object? sender, EventArgs e)
    {
        _countdownRemaining--;
        if (_countdownRemaining > 0)
        {
            StatusTitle = $"A aguardar foco ({_countdownRemaining}s)...";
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
            StartSessionFor(target.Hwnd, target.DisplayName);
        }
        else
        {
            StatusTitle = "Pronto";
            StatusDetail = "A janela em primeiro plano é o próprio FutureFrame ou o Ambiente de Trabalho.";
            ErrorMessage = "Não foi detetada uma janela válida em foco ao fim da contagem. Alterna para o jogo durante a contagem ou escolhe a janela diretamente na lista.";
            NotifyStateChanged();
        }
    }

    private void StartSessionFor(IntPtr hwnd, string label)
    {
        StopScaling();
        ErrorMessage = null;

        _session = new ScalingSession(hwnd, _appSettings.Render);
        _session.StatsUpdated += OnStatsUpdated;
        _session.SessionEnded += OnSessionEnded;

        StatusTitle = "Escalonamento Ativo";
        StatusDetail = label;
        TelemetryText = "A inicializar captura Direct3D 11...";
        NotifyStateChanged();
    }

    public void StopScaling()
    {
        if (_countdownTimer.IsEnabled)
            _countdownTimer.Stop();

        var existing = Interlocked.Exchange(ref _session, null);
        if (existing != null)
        {
            existing.StatsUpdated -= OnStatsUpdated;
            existing.SessionEnded -= OnSessionEnded;
            existing.Dispose();
        }

        StatusTitle = "Pronto";
        StatusDetail = "Seleciona uma janela ou usa o atalho global dentro do jogo em modo janela.";
        TelemetryText = "Sem sessão ativa";
        NotifyStateChanged();
    }

    private void OnStatsUpdated(SessionStats stats)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (!IsActive) return;
            TelemetryText = stats.FrameGen == FrameGenMode.X2
                ? $"{stats.CaptureFps:0} → {stats.OutputFps:0} FPS  •  {stats.SourceWidth}×{stats.SourceHeight} → {stats.OutputWidth}×{stats.OutputHeight} ({stats.ScaleFactor:0.00}×)  •  FG 2×"
                : $"{stats.OutputFps:0} FPS  •  {stats.SourceWidth}×{stats.SourceHeight} → {stats.OutputWidth}×{stats.OutputHeight} ({stats.ScaleFactor:0.00}×)";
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

            StatusTitle = "Pronto";
            StatusDetail = "Sessão terminada.";
            TelemetryText = "Sem sessão ativa";
            NotifyStateChanged();
        });
    }

    private void UpdateRender(RenderSettings updated, [CallerMemberName] string? prop = null, params string[] extraProps)
    {
        _appSettings.Render = updated;
        _session?.UpdateSettings(updated);
        SaveSettings();
        if (prop != null) OnPropertyChanged(prop);
        foreach (var p in extraProps) OnPropertyChanged(p);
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
        _countdownTimer.Stop();
        var s = Interlocked.Exchange(ref _session, null);
        s?.Dispose();
    }
}
