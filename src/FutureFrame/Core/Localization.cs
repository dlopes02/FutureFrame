using System.ComponentModel;

namespace FutureFrame.Core;

/// <summary>
/// Runtime PT/EN localization provider. Bindings can target <see cref="Instance"/> via indexer
/// (<c>{Binding [Key], Source={x:Static core:Localization.Instance}, Mode=OneWay}</c>) and
/// C# callers can use <see cref="Get"/> / <see cref="Format"/> and subscribe to <see cref="LanguageChanged"/>.
/// </summary>
public sealed class Localization : INotifyPropertyChanged
{
    public const string Portuguese = "pt";
    public const string English = "en";

    public static Localization Instance { get; } = new();

    private string _language = Portuguese;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<string>? LanguageChanged;

    public string Language
    {
        get => _language;
        set
        {
            string normalized = Normalize(value);
            if (_language == normalized) return;
            _language = normalized;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPortuguese)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnglish)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            LanguageChanged?.Invoke(_language);
        }
    }

    public bool IsPortuguese => _language == Portuguese;
    public bool IsEnglish => _language == English;

    public string this[string key] => Get(key);

    public static string Normalize(string? lang)
        => string.Equals(lang?.Trim(), English, StringComparison.OrdinalIgnoreCase)
            ? English
            : Portuguese;

    public static string Get(string key)
    {
        var dict = Instance._language == English ? EnStrings : PtStrings;
        if (dict.TryGetValue(key, out var value))
            return value;
        return PtStrings.TryGetValue(key, out var fallback) ? fallback : key;
    }

    public static string Format(string key, params object[] args)
        => string.Format(Get(key), args);

    internal static readonly IReadOnlyDictionary<string, string> PtStrings = new Dictionary<string, string>
    {
        // Window & Hero
        ["WindowTitle"] = "FutureFrame — Ampliação e Geração de Frames",
        ["HeroProfilePrefix"] = "Perfil: ",
        ["InGameShortcutLabel"] = "Atalho no jogo",
        ["InGameShortcutTooltip"] = "Prime este atalho dentro do jogo para ligar ou desligar instantaneamente",
        ["ActionBtnAutoName"] = "Iniciar ou parar ampliação",
        ["LangSwitcherAutoName"] = "Idioma da interface",
        ["LangPtTooltip"] = "Português",
        ["LangEnTooltip"] = "Inglês",

        // Side navigation
        ["NavImage"] = "Imagem",
        ["NavFrames"] = "Frames",
        ["NavWindow"] = "Janela",
        ["NavProfiles"] = "Perfis",
        ["NavHud"] = "Contador",
        ["NavSystem"] = "Sistema",

        // 1-2-3 Strip
        ["Step1Pre"] = "Jogo em ",
        ["Step1Bold"] = "modo janela",
        ["Step1Post"] = " (ex.: 720p)",
        ["Step2Pre"] = "Escolhe ",
        ["Step2Bold1"] = "Ampliação",
        ["Step2Mid"] = " e/ou ",
        ["Step2Bold2"] = "Geração de Frames",
        ["Step3Pre"] = "Clica no jogo e prime ",

        // Error banner
        ["BtnGotIt"] = "Entendido",
        ["DismissErrorAutoName"] = "Fechar aviso de erro",

        // Card A: Image Upscaling
        ["SectionUpscaling"] = "Ampliação de Imagem",
        ["LabelQualityAlgorithm"] = "Qualidade e algoritmo",
        ["ScalingTypeAutoName"] = "Algoritmo de ampliação",
        ["LabelScreenFit"] = "Ajuste ao monitor",
        ["ScaleModeAutoName"] = "Modo de proporção",
        ["LabelScaleMultiplier"] = "Multiplicador de escala",
        ["CustomFactorAutoName"] = "Fator de escala personalizado",
        ["LabelSharpness"] = "Nitidez dos detalhes",
        ["SharpnessAutoName"] = "Nitidez",
        ["SharpnessHint"] = "Para jogos 3D: 40%–60%. Com 0%, não há nitidez extra.",

        // Card B: Target Window Selection
        ["SectionTargetWindow"] = "Como Escolher a Janela",
        ["RadioAutoDetect"] = "Detetar automaticamente a janela ativa após a contagem (mais fácil)",
        ["RadioAutoDetectAutoName"] = "Capturar a janela em foco após a contagem decrescente",
        ["LabelSwitchDelay"] = "Tempo para mudar para o jogo:",
        ["CountdownSecondsAutoName"] = "Segundos de contagem decrescente",
        ["RadioManualWindow"] = "Selecionar manualmente uma janela aberta:",
        ["RadioManualWindowAutoName"] = "Escolher uma janela aberta específica",
        ["WindowsListAutoName"] = "Lista de janelas abertas",
        ["BtnRefresh"] = "Atualizar",
        ["BtnRefreshTooltip"] = "Atualizar a lista de janelas abertas",
        ["BtnRefreshAutoName"] = "Atualizar lista de janelas",

        // Card C: Profiles & Auto-Scale
        ["SectionProfiles"] = "Perfis por Jogo e Ampliação Automática",
        ["AutoScaleToggle"] = "Ampliação automática",
        ["AutoScaleToggleTooltip"] = "Quando está ligada, inicia a ampliação assim que abres um jogo cujo perfil tenha a ampliação automática ativa.",
        ["AutoScaleToggleAutoName"] = "Ativar a ampliação automática global",
        ["ProfileEditingHint"] = "Perfil em edição (as opções desta janela são guardadas neste perfil):",
        ["ProfileSelectAutoName"] = "Selecionar perfil de jogo",
        ["BtnDelete"] = "Apagar",
        ["BtnDeleteTooltip"] = "Apagar este perfil personalizado",
        ["BtnDeleteAutoName"] = "Apagar perfil selecionado",
        ["CheckProfileAutoScale"] = "Ampliar automaticamente quando este jogo entra em foco",
        ["CheckProfileAutoScaleAutoName"] = "Ampliação automática para este perfil",
        ["ProfileAddHint"] = "Adicionar um perfil para um jogo (ex.: eldenring, cs2, Cyberpunk2077):",
        ["NewProfileProcessTooltip"] = "Escreve o nome do ficheiro do jogo, sem «.exe», ou clica em «Usar janela aberta»",
        ["NewProfileProcessAutoName"] = "Nome do processo do jogo",
        ["BtnUseOpenWindow"] = "Usar janela aberta",
        ["BtnUseOpenWindowTooltip"] = "Preenche automaticamente com o jogo selecionado na lista de janelas",
        ["BtnUseOpenWindowAutoName"] = "Preencher processo a partir da janela",
        ["BtnCreateProfile"] = "+ Criar",
        ["BtnCreateProfileAutoName"] = "Criar novo perfil de jogo",

        // Card D: Frame Generation
        ["SectionFrameGen"] = "Geração de Frames",
        ["BadgeExperimental"] = "Experimental",
        ["BadgeRtxOfaDetected"] = "RTX OFA disponível",
        ["BadgeRtxOfaTooltip"] = "Foi detetado o chip dedicado NVIDIA Optical Flow Accelerator (RTX) nesta placa gráfica.",
        ["BadgeHlslUniversal"] = "Motor HLSL",
        ["BadgeHlslUniversalTooltip"] = "Não foi detetado nenhum chip NVIDIA OFA — é usado o motor universal HLSL, compatível com qualquer placa gráfica.",
        ["LabelMultiplyMode"] = "Multiplicador de FPS",
        ["FrameGenModeAutoName"] = "Modo de geração de frames",
        ["LabelAdaptiveTargetFps"] = "FPS alvo (adaptativo)",
        ["AdaptiveTargetFpsAutoName"] = "FPS alvo do modo adaptativo",
        ["AdaptiveTargetFpsHint"] = "Define um valor igual ou ligeiramente inferior à taxa de atualização do teu monitor (ex.: 120, 144, 180, 240 ou 540 Hz).",
        ["LabelFrameGenEngine"] = "Motor de fluxo ótico",
        ["FrameGenEngineAutoName"] = "Motor de geração de frames",
        ["EngineNvidiaOfaFallbackWarning"] = "Nota: o NVIDIA OFA não foi detetado nesta placa gráfica — o FutureFrame usará automaticamente o HLSL Qualidade.",
        ["FrameGenTip"] = "Dica: em jogos pesados (GPU a 99%), limita os FPS dentro do jogo (ex.: 45–60 FPS) e desliga o VSync do jogo, para deixar margem de GPU ao FutureFrame.",

        // Card E: In-Game HUD
        ["SectionHud"] = "Contador no Ecrã",
        ["CheckShowFps"] = "Mostrar o contador de FPS e a escala sobre o jogo",
        ["CheckShowFpsAutoName"] = "Mostrar o contador de FPS",
        ["CheckShowFrametime"] = "Mostrar o tempo de cada frame em milissegundos (ms)",
        ["CheckShowFrametimeAutoName"] = "Mostrar o tempo de cada frame em milissegundos",
        ["LabelHudPosition"] = "Posição no ecrã:",
        ["HudPositionAutoName"] = "Posição do contador no ecrã",
        ["HudPositionHint"] = "Podes mudar de canto a qualquer momento, por exemplo se o jogo tiver um minimapa no topo.",

        // Card F: Display, Cursor & System
        ["SectionSystem"] = "Ecrã, Cursor e Sistema",
        ["CheckVSync"] = "Sincronização vertical (VSync — evita cortes na imagem)",
        ["CheckVSyncAutoName"] = "Sincronização vertical (VSync)",
        ["CheckCaptureCursor"] = "Desenhar o cursor do rato na imagem ampliada",
        ["CheckCaptureCursorAutoName"] = "Desenhar o cursor na imagem ampliada",
        ["CheckClipCursor"] = "Prender o cursor dentro da janela do jogo",
        ["CheckClipCursorAutoName"] = "Prender o cursor dentro da janela do jogo",
        ["CheckHideSystemCursor"] = "Esconder o cursor original do Windows durante o jogo",
        ["CheckHideSystemCursorAutoName"] = "Esconder o cursor original do Windows",
        ["CheckMinimizeToTray"] = "Minimizar para junto do relógio ao fechar no X",
        ["CheckMinimizeToTrayAutoName"] = "Minimizar para junto do relógio ao fechar",
        ["CheckStartMinimized"] = "Abrir o FutureFrame já minimizado junto do relógio",
        ["CheckStartMinimizedAutoName"] = "Iniciar minimizado junto do relógio",
        ["LabelChangeHotkey"] = "Mudar o atalho global (ligar/desligar)",
        ["HintChangeHotkey"] = "Clica no botão à direita e prime as teclas que queres usar.",
        ["HotkeyButtonAutoName"] = "Configurar atalho global",

        // Options (Scaling, ScaleMode, FrameGen, HUD)
        ["ScalingFsrLabel"] = "AMD FSR 1.0 (Recomendado — Jogos 3D)",
        ["ScalingFsrDesc"] = "Reconstrói as arestas diagonais e aplica nitidez RCAS. Ideal para jogos 3D em qualquer placa gráfica.",
        ["ScalingNisLabel"] = "NVIDIA Image Scaling (Alternativa — Jogos 3D)",
        ["ScalingNisDesc"] = "Filtro direcional de 6 amostras da NVIDIA, com nitidez adaptativa, em qualquer placa gráfica. Até 2×; acima disso usa o FSR.",
        ["ScalingIntegerLabel"] = "Inteiro (Píxeis Exatos — Jogos 2D e Retro)",
        ["ScalingIntegerDesc"] = "Multiplica cada píxel por um número inteiro (2×, 3×). Perfeito para pixel art, jogos 2D e retro.",
        ["ScalingBicubicLabel"] = "Bicúbico (Recomendado — Filmes, Séries e Anime)",
        ["ScalingBicubicDesc"] = "Interpolação suave de 9 amostras — ótimo equilíbrio para vídeo, anime e interfaces.",
        ["ScalingBilinearLabel"] = "Bilinear (Ultraleve — PCs Modestos)",
        ["ScalingBilinearDesc"] = "Filtragem linear simples com custo quase nulo na GPU.",
        ["ScalingNearestLabel"] = "Vizinho Mais Próximo (Pixelizado — Escala Livre)",
        ["ScalingNearestDesc"] = "Repete o píxel mais próximo, sem suavização (permite escalas não inteiras).",
        ["ScalingOffLabel"] = "Desativado (1:1 — Só Geração de Frames)",
        ["ScalingOffDesc"] = "Mantém o tamanho original, centrado — útil se quiseres usar apenas a geração de frames.",

        ["ScaleModeFitLabel"] = "Ajustar ao ecrã (manter a proporção)",
        ["ScaleModeStretchLabel"] = "Esticar para preencher todo o ecrã",
        ["ScaleModeCustomLabel"] = "Fator de escala manual (1.0× – 4.0×)",

        ["FrameGenOffLabel"] = "Desativada (menor latência)",
        ["FrameGenOffDesc"] = "Apresenta apenas os frames nativos do jogo, com a menor latência possível.",
        ["FrameGenOffShort"] = "Desl.",
        ["FrameGenX2Label"] = "Fluxo ótico 2× (duplica os FPS)",
        ["FrameGenX2Desc"] = "Gera 1 frame intermédio por cada par real (ex.: 60 → 120 FPS). O melhor equilíbrio entre qualidade e fluidez.",
        ["FrameGenX3Label"] = "Fluxo ótico 3× (triplica os FPS)",
        ["FrameGenX3Desc"] = "Gera 2 frames intermédios por cada par real (ex.: 40 → 120 FPS). Ideal para monitores de 120–144 Hz.",
        ["FrameGenX4Label"] = "Fluxo ótico 4× (quadruplica os FPS)",
        ["FrameGenX4Desc"] = "Gera 3 frames intermédios por cada par real (ex.: 45 → 180 FPS ou 60 → 240 FPS). Para monitores de 144–240 Hz.",
        ["FrameGenX5Label"] = "Fluxo ótico 5× (quintuplica os FPS)",
        ["FrameGenX5Desc"] = "Gera 4 frames intermédios por cada par real (ex.: 48 → 240 FPS). Fluidez máxima em monitores de 240 Hz ou mais.",
        ["FrameGenAdaptiveLabel"] = "Adaptativo (FPS alvo)",
        ["FrameGenAdaptiveDesc"] = "Gera frames dinamicamente para manter um valor fixo de FPS (ex.: 144 ou 180 FPS), mesmo quando os FPS do jogo oscilam.",

        ["EngineAutoLabel"] = "Automático (Recomendado)",
        ["EngineAutoDesc"] = "Usa o chip NVIDIA Optical Flow das RTX, se estiver disponível, ou o HLSL Qualidade nas restantes placas gráficas. A melhor escolha para jogos e filmes.",
        ["EngineNvidiaOfaLabel"] = "NVIDIA OFA (Hardware RTX)",
        ["EngineNvidiaOfaDesc"] = "Chip dedicado das RTX 20/30/40/50: muito preciso em jogos e filmes, quase sem ocupar a parte da placa que desenha o jogo. Protege o HUD.",
        ["EngineHlslQualityLabel"] = "HLSL Qualidade (AMD, Intel e Anime)",
        ["EngineHlslQualityDesc"] = "Funciona em qualquer placa gráfica, com uma grelha de maior resolução. Experimenta-o também numa RTX para ver anime. Protege o HUD.",
        ["EngineHlslFastLabel"] = "HLSL Leve (Placas Mais Modestas)",
        ["EngineHlslFastDesc"] = "Um pouco mais leve do que o HLSL Qualidade, com uma grelha mais compacta. Para portáteis e gráficos integrados sem RTX. Protege o HUD.",

        ["HudTopLeftLabel"] = "Canto superior esquerdo",
        ["HudTopRightLabel"] = "Canto superior direito",
        ["HudBottomLeftLabel"] = "Canto inferior esquerdo",
        ["HudBottomRightLabel"] = "Canto inferior direito",

        // Profiles & Status & ViewModel messages
        ["ProfileDefault"] = "Padrão (Global)",
        ["ProfileFallbackName"] = "Perfil",
        ["StatusReady"] = "Pronto",
        ["StatusDetailReady"] = "Seleciona uma janela ou usa o atalho global dentro do jogo, em modo janela.",
        ["TelemetryNoSession"] = "Sem sessão ativa",
        ["TelemetryInitializing"] = "A inicializar a captura Direct3D 11...",
        ["HotkeyRecording"] = "Prime as teclas... (Esc cancela)",
        ["ActionStop"] = "Parar ampliação",
        ["ActionCancelCountdown"] = "Cancelar ({0}s)...",
        ["ActionScaleIn"] = "Ampliar em {0}s",
        ["ActionScaleNow"] = "Ampliar agora",
        ["StatusWaitingFocus"] = "A aguardar pelo jogo ({0}s)...",
        ["StatusDetailCountingDown"] = "Muda agora para a janela do jogo que queres ampliar.",
        ["StatusDetailForegroundInvalid"] = "A janela em primeiro plano é o próprio FutureFrame ou o ambiente de trabalho.",
        ["StatusActive"] = "Ampliação ativa",
        ["StatusDetailSessionEnded"] = "Sessão terminada.",

        // Error messages
        ["ErrNoEligibleWindowToFill"] = "Não há nenhuma janela aberta que sirva para preencher o perfil.",
        ["ErrSpecifyProcessName"] = "Indica o nome do processo do jogo (ex.: eldenring) ou clica em «Usar janela aberta».",
        ["ErrProfileExists"] = "Já existe um perfil para «{0}». Foi selecionado para edição.",
        ["ErrNoForegroundWindow"] = "Não há nenhuma janela em primeiro plano que possa ser ampliada. Põe o jogo em modo janela, clica nele e prime o atalho.",
        ["ErrSelectWindowOrFocusMode"] = "Seleciona uma janela da lista ou escolhe a deteção automática.",
        ["ErrNoValidForegroundAfterCountdown"] = "Não foi detetada nenhuma janela válida no fim da contagem. Muda para o jogo durante a contagem ou escolhe a janela diretamente na lista.",
        ["ErrRegisterHotkey"] = "Não foi possível registar o atalho global «{0}» (pode estar a ser usado por outra aplicação). Escolhe outra combinação.",
        ["ErrHotkeyModifierRequired"] = "Usa pelo menos uma tecla modificadora (Ctrl, Alt ou Shift) ou uma tecla F1–F12.",

        // Tray
        ["TrayOpen"] = "Abrir FutureFrame",
        ["TrayStartScaling"] = "Iniciar ampliação",
        ["TrayStopScaling"] = "Parar ampliação",
        ["TrayExit"] = "Sair do FutureFrame",
        ["TrayReady"] = "FutureFrame — Pronto",
        ["TrayActiveTarget"] = "FutureFrame — Ativo: {0}",
        ["TrayActive"] = "FutureFrame — Ampliação ativa",
        ["TrayBackground"] = "FutureFrame — Em segundo plano",
        ["TrayBalloonText"] = "A aplicação continua ativa junto do relógio, com o atalho global e a ampliação automática a funcionar. Clica com o botão direito no ícone para sair.",

        // ScalingSession & App
        ["ErrWindowNoLongerExists"] = "A janela selecionada já não existe.",
        ["ErrCaptureNotSupported"] = "A captura de janelas do Windows (Windows.Graphics.Capture) não é suportada neste sistema.",
        ["ErrMonitorNotDetermined"] = "Não foi possível determinar o monitor de destino.",
        ["UnexpectedErrorTitle"] = "FutureFrame — Erro inesperado",
    };

    internal static readonly IReadOnlyDictionary<string, string> EnStrings = new Dictionary<string, string>
    {
        // Window & Hero
        ["WindowTitle"] = "FutureFrame — Upscaling & Frame Generation",
        ["HeroProfilePrefix"] = "Profile: ",
        ["InGameShortcutLabel"] = "In-game hotkey",
        ["InGameShortcutTooltip"] = "Press this hotkey inside the game to toggle scaling on or off instantly",
        ["ActionBtnAutoName"] = "Start or stop scaling",
        ["LangSwitcherAutoName"] = "Interface language",
        ["LangPtTooltip"] = "Portuguese",
        ["LangEnTooltip"] = "English",

        // Side navigation
        ["NavImage"] = "Image",
        ["NavFrames"] = "Frames",
        ["NavWindow"] = "Window",
        ["NavProfiles"] = "Profiles",
        ["NavHud"] = "Counter",
        ["NavSystem"] = "System",

        // 1-2-3 Strip
        ["Step1Pre"] = "Game in ",
        ["Step1Bold"] = "windowed mode",
        ["Step1Post"] = " (e.g., 720p)",
        ["Step2Pre"] = "Choose ",
        ["Step2Bold1"] = "Upscaling",
        ["Step2Mid"] = " and/or ",
        ["Step2Bold2"] = "Frame Generation",
        ["Step3Pre"] = "Click the game and press ",

        // Error banner
        ["BtnGotIt"] = "Got it",
        ["DismissErrorAutoName"] = "Dismiss error alert",

        // Card A: Image Upscaling
        ["SectionUpscaling"] = "Image Upscaling",
        ["LabelQualityAlgorithm"] = "Quality / Algorithm",
        ["ScalingTypeAutoName"] = "Scaling algorithm",
        ["LabelScreenFit"] = "Screen Fit",
        ["ScaleModeAutoName"] = "Aspect ratio mode",
        ["LabelScaleMultiplier"] = "Scale Multiplier",
        ["CustomFactorAutoName"] = "Custom scale factor",
        ["LabelSharpness"] = "Detail Sharpness",
        ["SharpnessAutoName"] = "Sharpness",
        ["SharpnessHint"] = "40%–60% recommended for 3D games. 0% disables extra sharpening.",

        // Card B: Target Window Selection
        ["SectionTargetWindow"] = "Target Window Selection",
        ["RadioAutoDetect"] = "Auto-detect active window after countdown (easiest)",
        ["RadioAutoDetectAutoName"] = "Capture focused window after countdown",
        ["LabelSwitchDelay"] = "Time to switch to the game:",
        ["CountdownSecondsAutoName"] = "Countdown seconds",
        ["RadioManualWindow"] = "Manually select an open window:",
        ["RadioManualWindowAutoName"] = "Choose a specific open window",
        ["WindowsListAutoName"] = "Open windows list",
        ["BtnRefresh"] = "Refresh",
        ["BtnRefreshTooltip"] = "Reload the list of open windows",
        ["BtnRefreshAutoName"] = "Refresh window list",

        // Card C: Profiles & Auto-Scale
        ["SectionProfiles"] = "Per-Game Profiles & Auto-Scale",
        ["AutoScaleToggle"] = "Auto-Scale",
        ["AutoScaleToggleTooltip"] = "When enabled, automatically starts scaling whenever you open a game with an Auto-Scale profile.",
        ["AutoScaleToggleAutoName"] = "Enable global Auto-Scale",
        ["ProfileEditingHint"] = "Profile being edited (the options in this window are saved to it):",
        ["ProfileSelectAutoName"] = "Select game profile",
        ["BtnDelete"] = "Delete",
        ["BtnDeleteTooltip"] = "Delete this custom profile",
        ["BtnDeleteAutoName"] = "Delete selected profile",
        ["CheckProfileAutoScale"] = "Auto-scale when this game gains focus",
        ["CheckProfileAutoScaleAutoName"] = "Auto-Scale for this profile",
        ["ProfileAddHint"] = "Add a profile for a game (e.g., eldenring, cs2, Cyberpunk2077):",
        ["NewProfileProcessTooltip"] = "Enter the name of the game's file, without \".exe\", or click \"Use open window\"",
        ["NewProfileProcessAutoName"] = "Game process name",
        ["BtnUseOpenWindow"] = "Use open window",
        ["BtnUseOpenWindowTooltip"] = "Auto-fill with the game selected in the window list",
        ["BtnUseOpenWindowAutoName"] = "Fill process from window",
        ["BtnCreateProfile"] = "+ Create",
        ["BtnCreateProfileAutoName"] = "Create new game profile",

        // Card D: Frame Generation
        ["SectionFrameGen"] = "Frame Generation",
        ["BadgeExperimental"] = "Experimental",
        ["BadgeRtxOfaDetected"] = "RTX OFA available",
        ["BadgeRtxOfaTooltip"] = "Dedicated NVIDIA Optical Flow Accelerator (RTX) hardware chip detected on this GPU.",
        ["BadgeHlslUniversal"] = "HLSL Engine",
        ["BadgeHlslUniversalTooltip"] = "No NVIDIA OFA hardware detected — using the universal HLSL engine compatible with any GPU.",
        ["LabelMultiplyMode"] = "FPS Multiplier",
        ["FrameGenModeAutoName"] = "Frame generation mode",
        ["LabelAdaptiveTargetFps"] = "Target FPS (Adaptive)",
        ["AdaptiveTargetFpsAutoName"] = "Adaptive mode target FPS",
        ["AdaptiveTargetFpsHint"] = "Set this equal to or slightly below your monitor's refresh rate (e.g., 120, 144, 180, 240, or 540 Hz).",
        ["LabelFrameGenEngine"] = "Optical Flow Engine",
        ["FrameGenEngineAutoName"] = "Frame generation engine",
        ["EngineNvidiaOfaFallbackWarning"] = "Note: NVIDIA OFA was not detected on this GPU — FutureFrame will fall back to HLSL Quality automatically.",
        ["FrameGenTip"] = "Tip: in GPU-heavy games (99% GPU), cap in-game FPS (e.g., 45–60 FPS) and disable in-game VSync to leave GPU headroom for FutureFrame.",

        // Card E: In-Game HUD
        ["SectionHud"] = "On-Screen Counter",
        ["CheckShowFps"] = "Show the FPS counter and scale over the game",
        ["CheckShowFpsAutoName"] = "Show FPS counter",
        ["CheckShowFrametime"] = "Show frame time in milliseconds (ms)",
        ["CheckShowFrametimeAutoName"] = "Show frame time in milliseconds",
        ["LabelHudPosition"] = "Screen position:",
        ["HudPositionAutoName"] = "HUD screen position",
        ["HudPositionHint"] = "You can switch corners at any time, for example if the game has a minimap at the top.",

        // Card F: Display, Cursor & System
        ["SectionSystem"] = "Display, Cursor & System",
        ["CheckVSync"] = "Vertical Sync (VSync — prevents screen tearing)",
        ["CheckVSyncAutoName"] = "Vertical sync (VSync)",
        ["CheckCaptureCursor"] = "Draw the mouse cursor on the scaled image",
        ["CheckCaptureCursorAutoName"] = "Draw the cursor on the scaled image",
        ["CheckClipCursor"] = "Confine the cursor to the game window",
        ["CheckClipCursorAutoName"] = "Confine cursor to game window",
        ["CheckHideSystemCursor"] = "Hide the original Windows cursor during gameplay",
        ["CheckHideSystemCursorAutoName"] = "Hide the original Windows cursor",
        ["CheckMinimizeToTray"] = "Minimize to the system tray when closing with X",
        ["CheckMinimizeToTrayAutoName"] = "Minimize to system tray on close",
        ["CheckStartMinimized"] = "Start FutureFrame minimized in the system tray",
        ["CheckStartMinimizedAutoName"] = "Start minimized in system tray",
        ["LabelChangeHotkey"] = "Change Global Hotkey (On/Off)",
        ["HintChangeHotkey"] = "Click the button on the right and press the keys you want to use.",
        ["HotkeyButtonAutoName"] = "Configure global hotkey",

        // Options (Scaling, ScaleMode, FrameGen, HUD)
        ["ScalingFsrLabel"] = "AMD FSR 1.0 (Recommended — 3D Games)",
        ["ScalingFsrDesc"] = "Reconstructs diagonal edges and applies RCAS sharpening. Ideal for 3D games on any GPU.",
        ["ScalingNisLabel"] = "NVIDIA Image Scaling (Alternative — 3D Games)",
        ["ScalingNisDesc"] = "NVIDIA's 6-tap directional filter with adaptive sharpening, on any GPU. Up to 2×; FSR is used above that.",
        ["ScalingIntegerLabel"] = "Integer (Pixel-Perfect — 2D / Retro Games)",
        ["ScalingIntegerDesc"] = "Multiplies each pixel by an exact whole number (2×, 3×). Perfect for pixel art, 2D, and retro games.",
        ["ScalingBicubicLabel"] = "Bicubic (Recommended — Movies, TV & Anime)",
        ["ScalingBicubicDesc"] = "Smooth 9-sample interpolation — great balance for video, anime, and UI.",
        ["ScalingBilinearLabel"] = "Bilinear (Ultra-Light — Low-End PCs)",
        ["ScalingBilinearDesc"] = "Simple linear filtering with near-zero GPU cost.",
        ["ScalingNearestLabel"] = "Nearest Neighbor (Pixelated — Free Scale)",
        ["ScalingNearestDesc"] = "Repeats the nearest pixel without smoothing (allows non-integer scales).",
        ["ScalingOffLabel"] = "Off (1:1 — Frame Generation Only)",
        ["ScalingOffDesc"] = "Keeps the original size, centered — useful if you only want frame generation.",

        ["ScaleModeFitLabel"] = "Fit to screen (keep aspect ratio)",
        ["ScaleModeStretchLabel"] = "Stretch to fill entire screen",
        ["ScaleModeCustomLabel"] = "Manual scale factor (1.0× – 4.0×)",

        ["FrameGenOffLabel"] = "Off (Lowest latency)",
        ["FrameGenOffDesc"] = "Shows only the game's native frames, with the lowest possible latency.",
        ["FrameGenOffShort"] = "Off",
        ["FrameGenX2Label"] = "2× Optical Flow (Double FPS)",
        ["FrameGenX2Desc"] = "Generates 1 intermediate frame per real pair (e.g., 60 → 120 FPS). The best balance of quality and smoothness.",
        ["FrameGenX3Label"] = "3× Optical Flow (Triple FPS)",
        ["FrameGenX3Desc"] = "Generates 2 intermediate frames per real pair (e.g., 40 → 120 FPS). Ideal for 120–144 Hz monitors.",
        ["FrameGenX4Label"] = "4× Optical Flow (Quadruple FPS)",
        ["FrameGenX4Desc"] = "Generates 3 intermediate frames per real pair (e.g., 45 → 180 FPS or 60 → 240 FPS). For 144–240 Hz monitors.",
        ["FrameGenX5Label"] = "5× Optical Flow (Quintuple FPS)",
        ["FrameGenX5Desc"] = "Generates 4 intermediate frames per real pair (e.g., 48 → 240 FPS). Maximum smoothness on monitors of 240 Hz or more.",
        ["FrameGenAdaptiveLabel"] = "Adaptive (Target FPS)",
        ["FrameGenAdaptiveDesc"] = "Dynamically generates frames to maintain a steady target FPS (e.g., 144 or 180 FPS), even when game FPS fluctuates.",

        ["EngineAutoLabel"] = "Auto (Recommended)",
        ["EngineAutoDesc"] = "Uses the NVIDIA Optical Flow chip on RTX cards when available, or HLSL Quality on other GPUs. The best choice for games and movies.",
        ["EngineNvidiaOfaLabel"] = "NVIDIA OFA (RTX Hardware)",
        ["EngineNvidiaOfaDesc"] = "Dedicated chip on RTX 20/30/40/50 cards: very accurate in games and movies, with almost no load on the part of the GPU that renders the game. Protects the HUD.",
        ["EngineHlslQualityLabel"] = "HLSL Quality (AMD, Intel & Anime)",
        ["EngineHlslQualityDesc"] = "Works on any GPU, with a higher-resolution motion grid. Also worth trying on an RTX card for anime. Protects the HUD.",
        ["EngineHlslFastLabel"] = "HLSL Light (Lower-End GPUs)",
        ["EngineHlslFastDesc"] = "Slightly lighter than HLSL Quality, with a more compact motion grid. For laptops and integrated graphics without RTX. Protects the HUD.",

        ["HudTopLeftLabel"] = "Top Left Corner",
        ["HudTopRightLabel"] = "Top Right Corner",
        ["HudBottomLeftLabel"] = "Bottom Left Corner",
        ["HudBottomRightLabel"] = "Bottom Right Corner",

        // Profiles & Status & ViewModel messages
        ["ProfileDefault"] = "Default (Global)",
        ["ProfileFallbackName"] = "Profile",
        ["StatusReady"] = "Ready",
        ["StatusDetailReady"] = "Select a window, or press the global hotkey inside a windowed game.",
        ["TelemetryNoSession"] = "No active session",
        ["TelemetryInitializing"] = "Initializing Direct3D 11 capture...",
        ["HotkeyRecording"] = "Press the keys... (Esc cancels)",
        ["ActionStop"] = "Stop Scaling",
        ["ActionCancelCountdown"] = "Cancel ({0}s)...",
        ["ActionScaleIn"] = "Scale in {0}s",
        ["ActionScaleNow"] = "Scale Now",
        ["StatusWaitingFocus"] = "Waiting for the game ({0}s)...",
        ["StatusDetailCountingDown"] = "Switch now to the game window you want to scale.",
        ["StatusDetailForegroundInvalid"] = "The foreground window is FutureFrame itself or the desktop.",
        ["StatusActive"] = "Scaling Active",
        ["StatusDetailSessionEnded"] = "Session ended.",

        // Error messages
        ["ErrNoEligibleWindowToFill"] = "There is no open window that can be used to fill in the profile.",
        ["ErrSpecifyProcessName"] = "Enter the game's process name (e.g., eldenring) or click \"Use open window\".",
        ["ErrProfileExists"] = "A profile for \"{0}\" already exists. It has been selected for editing.",
        ["ErrNoForegroundWindow"] = "There is no foreground window that can be scaled. Put the game in windowed mode, click it, and press the hotkey.",
        ["ErrSelectWindowOrFocusMode"] = "Select a window from the list or choose auto-detect.",
        ["ErrNoValidForegroundAfterCountdown"] = "No valid window was detected when the countdown ended. Switch to the game during the countdown or pick the window directly from the list.",
        ["ErrRegisterHotkey"] = "Could not register the global hotkey \"{0}\" (it may be in use by another application). Choose another combination.",
        ["ErrHotkeyModifierRequired"] = "Use at least one modifier key (Ctrl, Alt, or Shift) or an F1–F12 key.",

        // Tray
        ["TrayOpen"] = "Open FutureFrame",
        ["TrayStartScaling"] = "Start Scaling",
        ["TrayStopScaling"] = "Stop Scaling",
        ["TrayExit"] = "Exit FutureFrame",
        ["TrayReady"] = "FutureFrame — Ready",
        ["TrayActiveTarget"] = "FutureFrame — Active: {0}",
        ["TrayActive"] = "FutureFrame — Scaling Active",
        ["TrayBackground"] = "FutureFrame — Running in background",
        ["TrayBalloonText"] = "The app keeps running in the system tray, with the global hotkey and Auto-Scale working. Right-click the icon to exit.",

        // ScalingSession & App
        ["ErrWindowNoLongerExists"] = "The selected window no longer exists.",
        ["ErrCaptureNotSupported"] = "Windows window capture (Windows.Graphics.Capture) is not supported on this system.",
        ["ErrMonitorNotDetermined"] = "Could not determine the target monitor.",
        ["UnexpectedErrorTitle"] = "FutureFrame — Unexpected error",
    };
}
