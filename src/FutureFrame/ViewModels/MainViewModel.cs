using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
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
    private readonly AutoScaleWatcher _autoScaleWatcher;

    private AppSettings _appSettings;
    private GameProfile _defaultProfile;
    private GameProfile _selectedProfile;
    private ScalingSession? _session;
    private WindowTarget? _selectedWindow;
    private bool _useForegroundCountdown = true;
    private bool _isRecordingHotkey;
    private int _countdownRemaining;
    private string _newProfileName = string.Empty;
    private string _newProfileProcess = string.Empty;
    private string _statusTitle = "Pronto";
    private string _statusDetail = "Seleciona uma janela ou usa o atalho global dentro do jogo em modo janela.";
    private string? _errorMessage;
    private string _telemetryText = "Sem sessão ativa";

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<Hotkey>? HotkeyChanged;
    public event Action<bool, string?>? ActiveStateChanged;

    public ObservableCollection<WindowTarget> Windows { get; } = [];
    public ObservableCollection<GameProfile> Profiles { get; } = [];

    public IReadOnlyList<OptionItem<ScalingType>> ScalingTypes { get; } =
    [
        new(ScalingType.Fsr, "AMD FSR 1.0 (Recomendado 3D)", "Reconstrói arestas diagonais + nitidez RCAS. Ideal para jogos 3D em qualquer placa gráfica."),
        new(ScalingType.Nis, "NVIDIA Image Scaling (NIS)", "Filtro direcional de 6 taps da NVIDIA com nitidez adaptativa (suporta até 2× em qualquer GPU)."),
        new(ScalingType.Integer, "Integer (Pixel-Perfect 2D)", "Multiplica cada píxel por um número inteiro exato (2×, 3×). Perfeito para pixel art, jogos 2D e retro."),
        new(ScalingType.Bicubic, "Bicubic (Catmull-Rom)", "Interpolação suave de 9 amostras — ótimo equilíbrio para vídeo, anime e interfaces."),
        new(ScalingType.Bilinear, "Bilinear (Ultra Leve)", "Filtragem linear simples com custo quase nulo na GPU."),
        new(ScalingType.Nearest, "Nearest Neighbour", "Vizinho mais próximo sem suavização (permite escalas não inteiras)."),
        new(ScalingType.Off, "Desativado (1:1 Original)", "Mantém o tamanho original centrado — útil se quiseres usar apenas a Geração de Frames."),
    ];

    public IReadOnlyList<OptionItem<ScaleMode>> ScaleModes { get; } =
    [
        new(ScaleMode.Fit, "Ajustar ao ecrã (manter proporção)"),
        new(ScaleMode.Stretch, "Esticar para preencher todo o ecrã"),
        new(ScaleMode.Custom, "Fator de escala manual (1.0× – 4.0×)"),
    ];

    public IReadOnlyList<OptionItem<FrameGenMode>> FrameGenModes { get; } =
    [
        new(FrameGenMode.Off, "Desativado (Latência mínima)", "Apresenta apenas os frames nativos do jogo sem adicionar latência."),
        new(FrameGenMode.X2, "2× Optical Flow (Duplica FPS)", "Gera 1 frame intermédio por par real (ex.: 60 → 120 FPS). Melhor equilíbrio qualidade/fluidez."),
        new(FrameGenMode.X3, "3× Optical Flow (Triplica FPS)", "Gera 2 frames intermédios por par real (ex.: 40 → 120 FPS). Ideal para monitores 120–144 Hz."),
        new(FrameGenMode.X4, "4× Optical Flow (Quadruplica FPS)", "Gera 3 frames intermédios por par real (ex.: 45 → 180 FPS ou 60 → 240 FPS). Para monitores 144–240 Hz."),
        new(FrameGenMode.X5, "5× Optical Flow (Quintuplica FPS)", "Gera 4 frames intermédios por par real (ex.: 48 → 240 FPS). Máxima fluidez em monitores 240+ Hz."),
    ];

    public IReadOnlyList<OptionItem<HudPosition>> HudPositions { get; } =
    [
        new(HudPosition.TopLeft, "Canto Superior Esquerdo"),
        new(HudPosition.TopRight, "Canto Superior Direito"),
        new(HudPosition.BottomLeft, "Canto Inferior Esquerdo"),
        new(HudPosition.BottomRight, "Canto Inferior Direito"),
    ];

    public RelayCommand RefreshWindowsCommand { get; }
    public RelayCommand ToggleScalingCommand { get; }
    public RelayCommand StartHotkeyRecordCommand { get; }
    public RelayCommand DismissErrorCommand { get; }
    public RelayCommand CreateProfileCommand { get; }
    public RelayCommand FillProfileFromWindowCommand { get; }
    public RelayCommand DeleteProfileCommand { get; }

    public MainViewModel(SettingsStore? store = null, Dispatcher? dispatcher = null)
    {
        _store = store ?? new SettingsStore();
        _dispatcher = dispatcher ?? Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _appSettings = _store.Load();

        _defaultProfile = new GameProfile
        {
            Id = GameProfile.DefaultId,
            Name = "Padrão (Global)",
            ProcessName = string.Empty,
            AutoScale = false,
            Render = _appSettings.Render,
        };

        Profiles.Add(_defaultProfile);
        foreach (var p in _appSettings.Profiles)
            Profiles.Add(p);
        _selectedProfile = _defaultProfile;

        _countdownTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, OnCountdownTick, _dispatcher);
        _countdownTimer.Stop();

        RefreshWindowsCommand = new RelayCommand(RefreshWindows);
        ToggleScalingCommand = new RelayCommand(ToggleScaling);
        StartHotkeyRecordCommand = new RelayCommand(() => IsRecordingHotkey = !IsRecordingHotkey);
        DismissErrorCommand = new RelayCommand(() => ErrorMessage = null);
        CreateProfileCommand = new RelayCommand(CreateProfile);
        FillProfileFromWindowCommand = new RelayCommand(FillProfileFromSelectedWindow);
        DeleteProfileCommand = new RelayCommand(DeleteSelectedProfile, () => !_selectedProfile.IsDefault);

        _autoScaleWatcher = new AutoScaleWatcher(
            _dispatcher,
            canTrigger: () => AutoScaleEnabled && !IsActive && !IsCountingDown,
            getProfiles: () => _appSettings.Profiles);
        _autoScaleWatcher.MatchFound += OnAutoScaleMatch;

        RefreshWindows();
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
            ErrorMessage = "Não há nenhuma janela elegível aberta para preencher o perfil.";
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
                ErrorMessage = "Indica o nome do processo do jogo (ex.: eldenring) ou clica em 'Da janela'.";
                return;
            }
        }

        string name = string.IsNullOrWhiteSpace(NewProfileName) ? proc : NewProfileName.Trim();
        var existing = _appSettings.Profiles.FirstOrDefault(p =>
            string.Equals(p.ProcessName, proc, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            SelectedProfile = existing;
            ErrorMessage = $"Já existe um perfil para '{proc}'. Selecionado para edição.";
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
        set => UpdateRender(_selectedProfile.Render with { FrameGen = value }, nameof(FrameGen), nameof(IsFrameGenActive), nameof(SelectedFrameGenDescription));
    }

    public bool IsFrameGenActive => FrameGen != FrameGenMode.Off;

    public string SelectedFrameGenDescription
        => FrameGenModes.FirstOrDefault(x => x.Value == FrameGen)?.Description ?? string.Empty;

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
            ErrorMessage = "Nenhuma janela elegível em primeiro plano para escalar. Coloca o jogo em modo janela em foco e prime o atalho.";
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
                ErrorMessage = "Seleciona uma janela da lista ou ativa o modo de janela em foco.";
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
            StartSessionFor(target.Hwnd, target.DisplayName, _selectedProfile.Render);
        }
        else
        {
            StatusTitle = "Pronto";
            StatusDetail = "A janela em primeiro plano é o próprio FutureFrame ou o Ambiente de Trabalho.";
            ErrorMessage = "Não foi detetada uma janela válida em foco ao fim da contagem. Alterna para o jogo durante a contagem ou escolhe a janela diretamente na lista.";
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

        StatusTitle = "Escalonamento Ativo";
        StatusDetail = label;
        TelemetryText = "A inicializar captura Direct3D 11...";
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

        StatusTitle = "Pronto";
        StatusDetail = "Seleciona uma janela ou usa o atalho global dentro do jogo em modo janela.";
        TelemetryText = "Sem sessão ativa";
        NotifyStateChanged();
        ActiveStateChanged?.Invoke(false, null);
    }

    private void OnStatsUpdated(SessionStats stats)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (!IsActive) return;
            string ft = ShowFrametime && stats.FrametimeMs > 0 ? $" ({stats.FrametimeMs:0.0} ms)" : string.Empty;
            int mult = stats.FrameGen.Multiplier();
            TelemetryText = mult > 1
                ? $"{stats.CaptureFps:0} → {stats.OutputFps:0} FPS{ft}  •  {stats.SourceWidth}×{stats.SourceHeight} → {stats.OutputWidth}×{stats.OutputHeight} ({stats.ScaleFactor:0.00}×)  •  FG {mult}×"
                : $"{stats.OutputFps:0} FPS{ft}  •  {stats.SourceWidth}×{stats.SourceHeight} → {stats.OutputWidth}×{stats.OutputHeight} ({stats.ScaleFactor:0.00}×)";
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
        OnPropertyChanged(nameof(SelectedFrameGenDescription));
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
        _autoScaleWatcher.Dispose();
        _countdownTimer.Stop();
        var s = Interlocked.Exchange(ref _session, null);
        s?.Dispose();
    }
}
