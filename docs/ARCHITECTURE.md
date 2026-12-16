# Arquitetura do FutureFrame

O **FutureFrame** captura qualquer janela no Windows através de `Windows.Graphics.Capture`, processa *upscaling* espacial e geração de frames (2×) inteiramente em GPU via **Direct3D 11**, e apresenta o resultado num *overlay* `DXGI Flip-Model` *click-through* de ecrã inteiro.

## Pipeline de Captura, Frame Generation e Upscaling

```mermaid
flowchart LR
    WGC["Windows.Graphics.Capture\n(Direct3D11CaptureFramePool)"] --> Crop["Recorte da Área Cliente\n(CopySubresourceRegion)"]
    Crop --> Hist["Ring Buffer GPU\n(Frame N-1 & Frame N)"]
    Hist --> FG{"Frame Gen 2×?"}
    FG -- "Sim (t = 0.5)" --> Pyr["Pirâmides de Luminância\n(1/4 e 1/16 R16_Float)"]
    Pyr --> Flow["Optical Flow Simétrico\n(Coarse L2 -> Refine L1)"]
    Flow --> Warp["Interpolação Compensada\n+ Fallback Anti-Oclusão"]
    Warp --> Scale["Scaler GPU\n(FSR 1.0 / NIS / Bicubic / Bilinear / Integer / Nearest)"]
    FG -- "Não / Frame Real" --> Scale
    Scale --> RCAS["Nitidez AMD RCAS\n(Opcional 0–100%)"]
    RCAS --> HUD["HUD Direct2D / DirectWrite\n(FPS & Escala)"]
    HUD --> Swap["DXGI FlipDiscard SwapChain\n(Overlay Click-Through)"]
```

## Isolamento do Overlay (Zero Loop de Feedback)

A janela de apresentação (`OverlayWindow`) combina três mecanismos nativos do Win32 / DWM:
1. **`WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOPMOST`**: todos os cliques de rato e entradas de teclado atravessam o *overlay* diretamente para o jogo por baixo sem nunca roubar o foco.
2. **`SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)`**: instrui o compositor DWM a excluir o *overlay* de qualquer sessão `Windows.Graphics.Capture`, impedindo o efeito de "espelho infinito".
3. **`MaximumFrameLatency = 1` + `DXGI_SWAP_EFFECT_FLIP_DISCARD` + `AllowTearing`**: minimiza a latência de apresentação e permite taxas de atualização variáveis (VRR / FreeSync / G-Sync) quando o VSync está desligado.

## Cadência Temporal da Geração de Frames 2×

Quando o modo **2× Optical Flow** está ativo e um novo frame `F_n` chega no instante `T`:
1. O motor calcula imediatamente o frame intermédio `F_{n-0.5}` entre `F_{n-1}` e `F_n` usando busca simétrica por blocos em dois níveis de pirâmide (`1/16` com raio 6 e `1/4` com raio 2 + regularização de movimento) e apresenta-o de imediato em `T`.
2. O frame real `F_n` é agendado para `T + 0.5 × Δt` (onde `Δt` é a média móvel exponencial do intervalo entre frames reais).
3. Se o jogo pausar ou exibir uma imagem estática, o último frame apresentado no ecrã é sempre o frame **real** `F_n` sem artefactos.

## Estrutura de Pastas

- `src/FutureFrame/Capture/` — Interop COM/WinRT (`IGraphicsCaptureItemInterop`, `IDirect3DDxgiInterfaceAccess`), `WindowCapture` e `WindowEnumerator`.
- `src/FutureFrame/Core/` — Modelos imutáveis (`RenderSettings`), geometria (`ScalingMath`), parsing de `Hotkey`, contadores `FpsCounter` / `FrameIntervalEstimator` e persistência JSON (`SettingsStore`).
- `src/FutureFrame/Interop/` — P/Invokes Win32, DWM, WinMM e Magnification API (`Native`).
- `src/FutureFrame/Rendering/` — `GpuContext`, `RenderTexture`, `Scaler`, `FrameInterpolator`, `HudRenderer` e `OverlayWindow`.
- `src/FutureFrame/Services/` — `ScalingSession` (thread de renderização dedicada), `GlobalHotkeyService` e `CursorGuard`.
- `src/FutureFrame/Shaders/` — Shaders HLSL (`Common.hlsl`, `Scale.hlsl`, `Fsr.hlsl`, `FrameGen.hlsl`) embutidos no binário.
- `src/FutureFrame/ViewModels/` & `Themes/` — Interface WPF MVVM com tema escuro responsivo.
- `tests/FutureFrame.Tests/` — Testes unitários, testes de GPU em D3D11 WARP e testes de integração.
