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
        ["WindowTitle"] = "FutureFrame — Escalonamento & Geração de Frames",
        ["HeroProfilePrefix"] = "Perfil: ",
        ["HeroSubtitle"] = "Aumenta a resolução e multiplica os FPS de qualquer jogo em modo janela",
        ["InGameShortcutLabel"] = "ATALHO NO JOGO",
        ["InGameShortcutTooltip"] = "Prime este atalho dentro do jogo para ligar ou desligar instantaneamente",
        ["ActionBtnAutoName"] = "Iniciar ou parar escalonamento",
        ["LangBadgeLabel"] = "IDIOMA",
        ["LangSwitcherAutoName"] = "Idioma da interface",
        ["LangPtTooltip"] = "Português",
        ["LangEnTooltip"] = "Inglês",

        // 1-2-3 Strip
        ["Step1Pre"] = "Jogo em ",
        ["Step1Bold"] = "Modo Janela",
        ["Step1Post"] = " (ex.: 720p)",
        ["Step2Pre"] = "Escolhe ",
        ["Step2Bold1"] = "Upscaling",
        ["Step2Mid"] = " e/ou ",
        ["Step2Bold2"] = "Frame Gen",
        ["Step3Pre"] = "Clica no jogo e prime ",

        // Error banner
        ["BtnGotIt"] = "Entendido",
        ["DismissErrorAutoName"] = "Fechar alerta de erro",

        // Card A: Image Upscaling
        ["SectionUpscaling"] = "Upscaling de Imagem",
        ["LabelQualityAlgorithm"] = "Qualidade / Algoritmo",
        ["ScalingTypeAutoName"] = "Algoritmo de escalonamento",
        ["LabelScreenFit"] = "Enquadramento no Monitor",
        ["ScaleModeAutoName"] = "Modo de proporção",
        ["LabelScaleMultiplier"] = "Multiplicador de Escala",
        ["CustomFactorAutoName"] = "Fator de escala personalizado",
        ["LabelSharpness"] = "Nitidez de Detalhe (Sharpening)",
        ["SharpnessAutoName"] = "Nitidez",
        ["SharpnessHint"] = "40%–60% recomendado para jogos 3D. 0% desativa a nitidez extra.",

        // Card B: Target Window Selection
        ["SectionTargetWindow"] = "Como Escolher a Janela",
        ["RadioAutoDetect"] = "Detetar automaticamente a janela ativa após contagem (mais fácil)",
        ["RadioAutoDetectAutoName"] = "Capturar janela em foco após contagem decrescente",
        ["LabelSwitchDelay"] = "Tempo para mudar para o jogo:",
        ["CountdownSecondsAutoName"] = "Segundos de contagem decrescente",
        ["RadioManualWindow"] = "Selecionar manualmente uma janela aberta:",
        ["RadioManualWindowAutoName"] = "Escolher uma janela aberta específica",
        ["WindowsListAutoName"] = "Lista de janelas abertas",
        ["BtnRefresh"] = "Atualizar",
        ["BtnRefreshTooltip"] = "Recarregar a lista de janelas abertas no Windows",
        ["BtnRefreshAutoName"] = "Atualizar lista de janelas",

        // Card C: Profiles & Auto-Scale
        ["SectionProfiles"] = "Perfis por Jogo & Auto-Scale",
        ["AutoScaleToggleTooltip"] = "Quando ligado, ativa sozinho o escalonamento assim que abres um jogo com perfil Auto-Scale",
        ["AutoScaleToggleAutoName"] = "Ativar Auto-Scale global",
        ["ProfileEditingHint"] = "Perfil em edição (as opções desta janela guardam-se neste perfil):",
        ["ProfileSelectAutoName"] = "Selecionar perfil de jogo",
        ["BtnDelete"] = "Apagar",
        ["BtnDeleteTooltip"] = "Apagar este perfil personalizado",
        ["BtnDeleteAutoName"] = "Apagar perfil selecionado",
        ["CheckProfileAutoScale"] = "Escalar automaticamente quando este jogo entra em foco",
        ["CheckProfileAutoScaleAutoName"] = "Auto-Scale para este perfil",
        ["ProfileAddHint"] = "Adicionar perfil para um jogo (ex.: eldenring, cs2, Cyberpunk2077):",
        ["NewProfileProcessTooltip"] = "Escreve o nome do .exe do jogo (sem .exe) ou clica em 'Usar janela aberta'",
        ["NewProfileProcessAutoName"] = "Nome do processo do jogo",
        ["BtnUseOpenWindow"] = "Usar janela aberta",
        ["BtnUseOpenWindowTooltip"] = "Preenche automaticamente com o jogo selecionado na lista de janelas",
        ["BtnUseOpenWindowAutoName"] = "Preencher processo a partir da janela",
        ["BtnCreateProfile"] = "+ Criar",
        ["BtnCreateProfileAutoName"] = "Criar novo perfil de jogo",

        // Card D: Frame Generation
        ["SectionFrameGen"] = "Geração de Frames (Multiplicador FPS)",
        ["BadgeExperimental"] = "Experimental",
        ["BadgeRtxOfaDetected"] = "RTX OFA Ativo",
        ["BadgeRtxOfaTooltip"] = "Chip dedicado NVIDIA Optical Flow Accelerator (RTX) detetado nesta placa gráfica.",
        ["BadgeHlslUniversal"] = "Motor HLSL",
        ["BadgeHlslUniversalTooltip"] = "Sem chip NVIDIA OFA detetado — a usar o motor universal HLSL compatível com qualquer GPU.",
        ["LabelMultiplyMode"] = "Modo de Multiplicação",
        ["FrameGenModeAutoName"] = "Modo de geração de frames",
        ["LabelAdaptiveTargetFps"] = "FPS Alvo (Adaptativo)",
        ["AdaptiveTargetFpsAutoName"] = "FPS alvo do modo adaptativo",
        ["AdaptiveTargetFpsHint"] = "Define igual ou ligeiramente abaixo dos Hz do teu monitor (ex.: 120, 144, 180, 240, 540 FPS).",
        ["LabelFrameGenEngine"] = "Motor de Optical Flow",
        ["FrameGenEngineAutoName"] = "Motor de geração de frames",
        ["EngineNvidiaOfaFallbackWarning"] = "Nota: NVIDIA OFA não foi detetado nesta GPU — o FutureFrame usará HLSL Qualidade automaticamente.",
        ["FrameGenTip"] = "Dica: em jogos pesados (GPU a 99%), limita os FPS dentro do jogo (ex.: 45–60 FPS) e desliga o VSync do jogo para deixar margem de GPU ao FutureFrame.",

        // Card E: In-Game HUD
        ["SectionHud"] = "Contador no Ecrã (HUD & Latência)",
        ["CheckShowFps"] = "Mostrar contador de FPS e escala sobre o jogo",
        ["CheckShowFpsAutoName"] = "Mostrar contador de FPS",
        ["CheckShowFrametime"] = "Mostrar tempo de frame em milissegundos (ms)",
        ["CheckShowFrametimeAutoName"] = "Mostrar frametime em milissegundos",
        ["LabelHudPosition"] = "Posição no ecrã:",
        ["HudPositionAutoName"] = "Posição do HUD no ecrã",
        ["HudPositionHint"] = "Muda de canto a qualquer momento se o jogo tiver minimapa no topo.",

        // Card F: Display, Cursor & System
        ["SectionSystem"] = "Ecrã, Cursor & Sistema",
        ["CheckVSync"] = "Sincronização Vertical (VSync — evita cortes na imagem)",
        ["CheckVSyncAutoName"] = "Sincronização vertical VSync",
        ["CheckCaptureCursor"] = "Desenhar o cursor do rato na imagem escalada",
        ["CheckCaptureCursorAutoName"] = "Capturar cursor",
        ["CheckClipCursor"] = "Prender o cursor dentro da janela do jogo (Clip Cursor)",
        ["CheckClipCursorAutoName"] = "Confinar cursor à janela do jogo",
        ["CheckHideSystemCursor"] = "Esconder o cursor original do Windows durante o jogo",
        ["CheckHideSystemCursorAutoName"] = "Ocultar cursor nativo do Windows",
        ["CheckMinimizeToTray"] = "Minimizar para junto ao relógio ao fechar no X",
        ["CheckMinimizeToTrayAutoName"] = "Minimizar para a barra de tarefas ao fechar",
        ["CheckStartMinimized"] = "Abrir o FutureFrame já minimizado junto ao relógio",
        ["CheckStartMinimizedAutoName"] = "Iniciar minimizado na barra de tarefas",
        ["LabelChangeHotkey"] = "Mudar Atalho Global (Ligar / Desligar)",
        ["HintChangeHotkey"] = "Clica no botão à direita e prime as teclas desejadas.",
        ["HotkeyButtonAutoName"] = "Configurar atalho global",

        // Options (Scaling, ScaleMode, FrameGen, HUD)
        ["ScalingFsrLabel"] = "AMD FSR 1.0 (Recomendado — Jogos 3D)",
        ["ScalingFsrDesc"] = "Reconstrói arestas diagonais + nitidez RCAS. Ideal para jogos 3D em qualquer placa gráfica.",
        ["ScalingNisLabel"] = "NVIDIA Image Scaling (Alternativa — Jogos 3D)",
        ["ScalingNisDesc"] = "Filtro direcional de 6 taps da NVIDIA com nitidez adaptativa (suporta até 2× em qualquer GPU).",
        ["ScalingIntegerLabel"] = "Integer (Pixel-Perfect — Jogos 2D / Retro)",
        ["ScalingIntegerDesc"] = "Multiplica cada píxel por um número inteiro exato (2×, 3×). Perfeito para pixel art, jogos 2D e retro.",
        ["ScalingBicubicLabel"] = "Bicubic (Recomendado — Filmes, Séries & Anime)",
        ["ScalingBicubicDesc"] = "Interpolação suave de 9 amostras — ótimo equilíbrio para vídeo, anime e interfaces.",
        ["ScalingBilinearLabel"] = "Bilinear (Ultra-Leve — PCs Fracos)",
        ["ScalingBilinearDesc"] = "Filtragem linear simples com custo quase nulo na GPU.",
        ["ScalingNearestLabel"] = "Nearest Neighbour (Pixelado — Escala Livre)",
        ["ScalingNearestDesc"] = "Vizinho mais próximo sem suavização (permite escalas não inteiras).",
        ["ScalingOffLabel"] = "Desativado (1:1 — Apenas Frame Gen)",
        ["ScalingOffDesc"] = "Mantém o tamanho original centrado — útil se quiseres usar apenas a Geração de Frames.",

        ["ScaleModeFitLabel"] = "Ajustar ao ecrã (manter proporção)",
        ["ScaleModeStretchLabel"] = "Esticar para preencher todo o ecrã",
        ["ScaleModeCustomLabel"] = "Fator de escala manual (1.0× – 4.0×)",

        ["FrameGenOffLabel"] = "Desativado (Latência mínima)",
        ["FrameGenOffDesc"] = "Apresenta apenas os frames nativos do jogo sem adicionar latência.",
        ["FrameGenX2Label"] = "2× Optical Flow (Duplica FPS)",
        ["FrameGenX2Desc"] = "Gera 1 frame intermédio por par real (ex.: 60 → 120 FPS). Melhor equilíbrio qualidade/fluidez.",
        ["FrameGenX3Label"] = "3× Optical Flow (Triplica FPS)",
        ["FrameGenX3Desc"] = "Gera 2 frames intermédios por par real (ex.: 40 → 120 FPS). Ideal para monitores 120–144 Hz.",
        ["FrameGenX4Label"] = "4× Optical Flow (Quadruplica FPS)",
        ["FrameGenX4Desc"] = "Gera 3 frames intermédios por par real (ex.: 45 → 180 FPS ou 60 → 240 FPS). Para monitores 144–240 Hz.",
        ["FrameGenX5Label"] = "5× Optical Flow (Quintuplica FPS)",
        ["FrameGenX5Desc"] = "Gera 4 frames intermédios por par real (ex.: 48 → 240 FPS). Máxima fluidez em monitores 240+ Hz.",
        ["FrameGenAdaptiveLabel"] = "Adaptativo (Alvo de FPS)",
        ["FrameGenAdaptiveDesc"] = "Gera frames dinamicamente para manter um objetivo fixo de FPS (ex.: 144 ou 180 FPS), mesmo quando o jogo oscila.",

        ["EngineAutoLabel"] = "Automático (Recomendado)",
        ["EngineAutoDesc"] = "Usa automaticamente o chip NVIDIA Optical Flow (RTX) se disponível, ou HLSL Qualidade nas restantes GPUs.",
        ["EngineNvidiaOfaLabel"] = "NVIDIA OFA (Hardware RTX)",
        ["EngineNvidiaOfaDesc"] = "Acelerador dedicado das RTX 20/30/40/50 + proteção anti-HUD. Máxima precisão de movimento com custo mínimo nos shaders.",
        ["EngineHlslQualityLabel"] = "HLSL Qualidade (Anti-HUD)",
        ["EngineHlslQualityDesc"] = "Fluxo ótico universal (NVIDIA/AMD/Intel) com grelha de maior resolução e proteção de menus/HUD estáticos.",
        ["EngineHlslFastLabel"] = "HLSL Ultra-Leve (Máx. FPS)",
        ["EngineHlslFastDesc"] = "Grelha ultra-compacta de custo mínimo na GPU — ideal para portáteis, iGPUs ou jogos que usam 95%+ da placa gráfica.",

        ["HudTopLeftLabel"] = "Canto Superior Esquerdo",
        ["HudTopRightLabel"] = "Canto Superior Direito",
        ["HudBottomLeftLabel"] = "Canto Inferior Esquerdo",
        ["HudBottomRightLabel"] = "Canto Inferior Direito",

        // Profiles & Status & ViewModel messages
        ["ProfileDefault"] = "Padrão (Global)",
        ["ProfileFallbackName"] = "Perfil",
        ["StatusReady"] = "Pronto",
        ["StatusDetailReady"] = "Seleciona uma janela ou usa o atalho global dentro do jogo em modo janela.",
        ["TelemetryNoSession"] = "Sem sessão ativa",
        ["TelemetryInitializing"] = "A inicializar captura Direct3D 11...",
        ["HotkeyRecording"] = "Prime combinação... (Esc cancela)",
        ["ActionStop"] = "Parar Escalonamento",
        ["ActionCancelCountdown"] = "Cancelar ({0}s)...",
        ["ActionScaleIn"] = "Escalar em {0}s",
        ["ActionScaleNow"] = "Escalar Agora",
        ["StatusWaitingFocus"] = "A aguardar foco ({0}s)...",
        ["StatusDetailCountingDown"] = "Alterna agora para a janela do jogo que queres escalar.",
        ["StatusDetailForegroundInvalid"] = "A janela em primeiro plano é o próprio FutureFrame ou o Ambiente de Trabalho.",
        ["StatusActive"] = "Escalonamento Ativo",
        ["StatusDetailSessionEnded"] = "Sessão terminada.",

        // Error messages
        ["ErrNoEligibleWindowToFill"] = "Não há nenhuma janela elegível aberta para preencher o perfil.",
        ["ErrSpecifyProcessName"] = "Indica o nome do processo do jogo (ex.: eldenring) ou clica em 'Usar janela aberta'.",
        ["ErrProfileExists"] = "Já existe um perfil para '{0}'. Selecionado para edição.",
        ["ErrNoForegroundWindow"] = "Nenhuma janela elegível em primeiro plano para escalar. Coloca o jogo em modo janela em foco e prime o atalho.",
        ["ErrSelectWindowOrFocusMode"] = "Seleciona uma janela da lista ou ativa o modo de janela em foco.",
        ["ErrNoValidForegroundAfterCountdown"] = "Não foi detetada uma janela válida em foco ao fim da contagem. Alterna para o jogo durante a contagem ou escolhe a janela diretamente na lista.",
        ["ErrRegisterHotkey"] = "Não foi possível registar o atalho global '{0}' (pode estar em uso por outra aplicação). Escolhe outra combinação.",
        ["ErrHotkeyModifierRequired"] = "Usa pelo menos uma tecla modificadora (Ctrl, Alt ou Shift) ou uma tecla F1–F12.",

        // Tray
        ["TrayOpen"] = "Abrir FutureFrame",
        ["TrayStartScaling"] = "Iniciar Escalonamento",
        ["TrayStopScaling"] = "Parar Escalonamento",
        ["TrayExit"] = "Sair do FutureFrame",
        ["TrayReady"] = "FutureFrame — Pronto",
        ["TrayActiveTarget"] = "FutureFrame — Ativo: {0}",
        ["TrayActive"] = "FutureFrame — Escalonamento Ativo",
        ["TrayBackground"] = "FutureFrame — Em segundo plano",
        ["TrayBalloonText"] = "A app continua ativa junto ao relógio (atalho global e Auto-Scale ligados). Clica com o botão direito no ícone para sair.",

        // ScalingSession & App
        ["ErrWindowNoLongerExists"] = "A janela selecionada já não existe.",
        ["ErrCaptureNotSupported"] = "Windows.Graphics.Capture não é suportado neste sistema.",
        ["ErrMonitorNotDetermined"] = "Não foi possível determinar o monitor de destino.",
        ["UnexpectedErrorTitle"] = "FutureFrame - erro inesperado",
    };

    internal static readonly IReadOnlyDictionary<string, string> EnStrings = new Dictionary<string, string>
    {
        // Window & Hero
        ["WindowTitle"] = "FutureFrame — Upscaling & Frame Generation",
        ["HeroProfilePrefix"] = "Profile: ",
        ["HeroSubtitle"] = "Upscale resolution and multiply FPS for any windowed game",
        ["InGameShortcutLabel"] = "IN-GAME HOTKEY",
        ["InGameShortcutTooltip"] = "Press this hotkey inside the game to toggle scaling on or off instantly",
        ["ActionBtnAutoName"] = "Start or stop scaling",
        ["LangBadgeLabel"] = "LANGUAGE",
        ["LangSwitcherAutoName"] = "Interface language",
        ["LangPtTooltip"] = "Portuguese",
        ["LangEnTooltip"] = "English",

        // 1-2-3 Strip
        ["Step1Pre"] = "Game in ",
        ["Step1Bold"] = "Windowed Mode",
        ["Step1Post"] = " (e.g., 720p)",
        ["Step2Pre"] = "Choose ",
        ["Step2Bold1"] = "Upscaling",
        ["Step2Mid"] = " and/or ",
        ["Step2Bold2"] = "Frame Gen",
        ["Step3Pre"] = "Focus the game and press ",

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
        ["LabelSharpness"] = "Detail Sharpness (Sharpening)",
        ["SharpnessAutoName"] = "Sharpness",
        ["SharpnessHint"] = "40%–60% recommended for 3D games. 0% disables extra sharpening.",

        // Card B: Target Window Selection
        ["SectionTargetWindow"] = "Target Window Selection",
        ["RadioAutoDetect"] = "Auto-detect active window after countdown (easiest)",
        ["RadioAutoDetectAutoName"] = "Capture focused window after countdown",
        ["LabelSwitchDelay"] = "Time to switch to game:",
        ["CountdownSecondsAutoName"] = "Countdown seconds",
        ["RadioManualWindow"] = "Manually select an open window:",
        ["RadioManualWindowAutoName"] = "Choose a specific open window",
        ["WindowsListAutoName"] = "Open windows list",
        ["BtnRefresh"] = "Refresh",
        ["BtnRefreshTooltip"] = "Reload the list of open Windows windows",
        ["BtnRefreshAutoName"] = "Refresh window list",

        // Card C: Profiles & Auto-Scale
        ["SectionProfiles"] = "Per-Game Profiles & Auto-Scale",
        ["AutoScaleToggleTooltip"] = "When enabled, automatically starts scaling whenever you open a game with an Auto-Scale profile",
        ["AutoScaleToggleAutoName"] = "Enable global Auto-Scale",
        ["ProfileEditingHint"] = "Editing profile (options in this window are saved to this profile):",
        ["ProfileSelectAutoName"] = "Select game profile",
        ["BtnDelete"] = "Delete",
        ["BtnDeleteTooltip"] = "Delete this custom profile",
        ["BtnDeleteAutoName"] = "Delete selected profile",
        ["CheckProfileAutoScale"] = "Auto-scale when this game enters focus",
        ["CheckProfileAutoScaleAutoName"] = "Auto-Scale for this profile",
        ["ProfileAddHint"] = "Add profile for a game (e.g., eldenring, cs2, Cyberpunk2077):",
        ["NewProfileProcessTooltip"] = "Enter the game's .exe name (without .exe) or click 'Use open window'",
        ["NewProfileProcessAutoName"] = "Game process name",
        ["BtnUseOpenWindow"] = "Use open window",
        ["BtnUseOpenWindowTooltip"] = "Auto-fill with the game selected in the window list",
        ["BtnUseOpenWindowAutoName"] = "Fill process from window",
        ["BtnCreateProfile"] = "+ Create",
        ["BtnCreateProfileAutoName"] = "Create new game profile",

        // Card D: Frame Generation
        ["SectionFrameGen"] = "Frame Generation (FPS Multiplier)",
        ["BadgeExperimental"] = "Experimental",
        ["BadgeRtxOfaDetected"] = "RTX OFA Ready",
        ["BadgeRtxOfaTooltip"] = "Dedicated NVIDIA Optical Flow Accelerator (RTX) hardware chip detected on this GPU.",
        ["BadgeHlslUniversal"] = "HLSL Engine",
        ["BadgeHlslUniversalTooltip"] = "No NVIDIA OFA hardware detected — using the universal HLSL engine compatible with any GPU.",
        ["LabelMultiplyMode"] = "Multiplication Mode",
        ["FrameGenModeAutoName"] = "Frame generation mode",
        ["LabelAdaptiveTargetFps"] = "Target FPS (Adaptive)",
        ["AdaptiveTargetFpsAutoName"] = "Adaptive mode target FPS",
        ["AdaptiveTargetFpsHint"] = "Set equal to or slightly below your monitor refresh rate (e.g., 120, 144, 180, 240, 540 FPS).",
        ["LabelFrameGenEngine"] = "Optical Flow Engine",
        ["FrameGenEngineAutoName"] = "Frame generation engine",
        ["EngineNvidiaOfaFallbackWarning"] = "Note: NVIDIA OFA was not detected on this GPU — FutureFrame will fall back to HLSL Quality automatically.",
        ["FrameGenTip"] = "Tip: in GPU-heavy games (99% GPU), cap in-game FPS (e.g., 45–60 FPS) and disable in-game VSync to leave GPU headroom for FutureFrame.",

        // Card E: In-Game HUD
        ["SectionHud"] = "On-Screen Counter (HUD & Latency)",
        ["CheckShowFps"] = "Show FPS and scaling counter over the game",
        ["CheckShowFpsAutoName"] = "Show FPS counter",
        ["CheckShowFrametime"] = "Show frame time in milliseconds (ms)",
        ["CheckShowFrametimeAutoName"] = "Show frametime in milliseconds",
        ["LabelHudPosition"] = "Screen position:",
        ["HudPositionAutoName"] = "HUD screen position",
        ["HudPositionHint"] = "Switch corners anytime if the game has a top minimap.",

        // Card F: Display, Cursor & System
        ["SectionSystem"] = "Display, Cursor & System",
        ["CheckVSync"] = "Vertical Sync (VSync — prevents screen tearing)",
        ["CheckVSyncAutoName"] = "Vertical sync VSync",
        ["CheckCaptureCursor"] = "Draw mouse cursor on scaled image",
        ["CheckCaptureCursorAutoName"] = "Capture cursor",
        ["CheckClipCursor"] = "Confine cursor to game window (Clip Cursor)",
        ["CheckClipCursorAutoName"] = "Confine cursor to game window",
        ["CheckHideSystemCursor"] = "Hide native Windows cursor during gameplay",
        ["CheckHideSystemCursorAutoName"] = "Hide native Windows cursor",
        ["CheckMinimizeToTray"] = "Minimize to system tray when closing (X)",
        ["CheckMinimizeToTrayAutoName"] = "Minimize to system tray on close",
        ["CheckStartMinimized"] = "Start FutureFrame minimized in system tray",
        ["CheckStartMinimizedAutoName"] = "Start minimized in system tray",
        ["LabelChangeHotkey"] = "Change Global Hotkey (Toggle On / Off)",
        ["HintChangeHotkey"] = "Click the button on the right and press your desired keys.",
        ["HotkeyButtonAutoName"] = "Configure global hotkey",

        // Options (Scaling, ScaleMode, FrameGen, HUD)
        ["ScalingFsrLabel"] = "AMD FSR 1.0 (Recommended — 3D Games)",
        ["ScalingFsrDesc"] = "Reconstructs diagonal edges + RCAS sharpening. Ideal for 3D games on any GPU.",
        ["ScalingNisLabel"] = "NVIDIA Image Scaling (Alternative — 3D Games)",
        ["ScalingNisDesc"] = "NVIDIA's 6-tap directional filter with adaptive sharpening (supports up to 2× on any GPU).",
        ["ScalingIntegerLabel"] = "Integer (Pixel-Perfect — 2D / Retro Games)",
        ["ScalingIntegerDesc"] = "Multiplies each pixel by an exact whole number (2×, 3×). Perfect for pixel art, 2D, and retro games.",
        ["ScalingBicubicLabel"] = "Bicubic (Recommended — Movies, Series & Anime)",
        ["ScalingBicubicDesc"] = "Smooth 9-sample interpolation — great balance for video, anime, and UI.",
        ["ScalingBilinearLabel"] = "Bilinear (Ultra-Light — Low-End PCs)",
        ["ScalingBilinearDesc"] = "Simple linear filtering with near-zero GPU cost.",
        ["ScalingNearestLabel"] = "Nearest Neighbour (Pixelated — Free Scale)",
        ["ScalingNearestDesc"] = "Nearest-neighbor without smoothing (allows non-integer scales).",
        ["ScalingOffLabel"] = "Off (1:1 — Frame Gen Only)",
        ["ScalingOffDesc"] = "Keeps original size centered — useful if you only want Frame Generation.",

        ["ScaleModeFitLabel"] = "Fit to screen (keep aspect ratio)",
        ["ScaleModeStretchLabel"] = "Stretch to fill entire screen",
        ["ScaleModeCustomLabel"] = "Manual scale factor (1.0× – 4.0×)",

        ["FrameGenOffLabel"] = "Off (Minimum latency)",
        ["FrameGenOffDesc"] = "Presents only native game frames without adding latency.",
        ["FrameGenX2Label"] = "2× Optical Flow (Double FPS)",
        ["FrameGenX2Desc"] = "Generates 1 intermediate frame per real pair (e.g., 60 → 120 FPS). Best quality/smoothness balance.",
        ["FrameGenX3Label"] = "3× Optical Flow (Triple FPS)",
        ["FrameGenX3Desc"] = "Generates 2 intermediate frames per real pair (e.g., 40 → 120 FPS). Ideal for 120–144 Hz monitors.",
        ["FrameGenX4Label"] = "4× Optical Flow (Quadruple FPS)",
        ["FrameGenX4Desc"] = "Generates 3 intermediate frames per real pair (e.g., 45 → 180 FPS or 60 → 240 FPS). For 144–240 Hz monitors.",
        ["FrameGenX5Label"] = "5× Optical Flow (Quintuple FPS)",
        ["FrameGenX5Desc"] = "Generates 4 intermediate frames per real pair (e.g., 48 → 240 FPS). Maximum smoothness on 240+ Hz monitors.",
        ["FrameGenAdaptiveLabel"] = "Adaptive (Target FPS)",
        ["FrameGenAdaptiveDesc"] = "Dynamically generates frames to maintain a steady target FPS (e.g., 144 or 180 FPS), even when game FPS fluctuates.",

        ["EngineAutoLabel"] = "Auto (Recommended)",
        ["EngineAutoDesc"] = "Automatically uses the NVIDIA Optical Flow (RTX) hardware chip when available, or HLSL Quality on other GPUs.",
        ["EngineNvidiaOfaLabel"] = "NVIDIA OFA (RTX Hardware)",
        ["EngineNvidiaOfaDesc"] = "Dedicated RTX 20/30/40/50 hardware accelerator + anti-HUD protection. Highest motion accuracy with minimal shader load.",
        ["EngineHlslQualityLabel"] = "HLSL Quality (Anti-HUD)",
        ["EngineHlslQualityDesc"] = "Universal GPU optical flow (NVIDIA/AMD/Intel) with higher-resolution grid and static HUD/UI protection.",
        ["EngineHlslFastLabel"] = "HLSL Ultra-Fast (Max FPS)",
        ["EngineHlslFastDesc"] = "Ultra-compact motion grid with minimal GPU cost — ideal for laptops, iGPUs, or games using 95%+ GPU.",

        ["HudTopLeftLabel"] = "Top Left Corner",
        ["HudTopRightLabel"] = "Top Right Corner",
        ["HudBottomLeftLabel"] = "Bottom Left Corner",
        ["HudBottomRightLabel"] = "Bottom Right Corner",

        // Profiles & Status & ViewModel messages
        ["ProfileDefault"] = "Default (Global)",
        ["ProfileFallbackName"] = "Profile",
        ["StatusReady"] = "Ready",
        ["StatusDetailReady"] = "Select a window or press the global hotkey inside a windowed game.",
        ["TelemetryNoSession"] = "No active session",
        ["TelemetryInitializing"] = "Initializing Direct3D 11 capture...",
        ["HotkeyRecording"] = "Press key combo... (Esc cancels)",
        ["ActionStop"] = "Stop Scaling",
        ["ActionCancelCountdown"] = "Cancel ({0}s)...",
        ["ActionScaleIn"] = "Scale in {0}s",
        ["ActionScaleNow"] = "Scale Now",
        ["StatusWaitingFocus"] = "Waiting for focus ({0}s)...",
        ["StatusDetailCountingDown"] = "Switch now to the game window you want to scale.",
        ["StatusDetailForegroundInvalid"] = "The foreground window is FutureFrame itself or the Desktop.",
        ["StatusActive"] = "Scaling Active",
        ["StatusDetailSessionEnded"] = "Session ended.",

        // Error messages
        ["ErrNoEligibleWindowToFill"] = "There is no eligible open window to fill the profile.",
        ["ErrSpecifyProcessName"] = "Enter the game's process name (e.g., eldenring) or click 'Use open window'.",
        ["ErrProfileExists"] = "A profile for '{0}' already exists. Selected for editing.",
        ["ErrNoForegroundWindow"] = "No eligible foreground window to scale. Focus the windowed game and press the hotkey.",
        ["ErrSelectWindowOrFocusMode"] = "Select a window from the list or enable focused-window mode.",
        ["ErrNoValidForegroundAfterCountdown"] = "No valid focused window was detected when the countdown ended. Switch to the game during the countdown or pick the window directly from the list.",
        ["ErrRegisterHotkey"] = "Could not register global hotkey '{0}' (it may be in use by another application). Choose another combination.",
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
        ["TrayBalloonText"] = "The app stays active in the system tray (global hotkey and Auto-Scale enabled). Right-click the icon to exit.",

        // ScalingSession & App
        ["ErrWindowNoLongerExists"] = "The selected window no longer exists.",
        ["ErrCaptureNotSupported"] = "Windows.Graphics.Capture is not supported on this system.",
        ["ErrMonitorNotDetermined"] = "Could not determine the target monitor.",
        ["UnexpectedErrorTitle"] = "FutureFrame - unexpected error",
    };
}
