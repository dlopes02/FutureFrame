# Arquitetura do FutureFrame

O **FutureFrame** captura qualquer janela no Windows através de `Windows.Graphics.Capture`, processa *upscaling* espacial e geração de frames (2×–5× e Adaptativa) inteiramente em GPU via **Direct3D 11** (com aceleração de hardware **NVIDIA Optical Flow Accelerator** opcional), e apresenta o resultado num *overlay* `DXGI Flip-Model` composto via **DirectComposition** *click-through* de ecrã inteiro.

## Pipeline de Captura, Frame Generation e Upscaling

```mermaid
flowchart LR
    WGC["Windows.Graphics.Capture\n(Direct3D11CaptureFramePool)"] --> Crop["Recorte da Área Cliente\n(CopySubresourceRegion)"]
    Crop --> Hist["Ring Buffer GPU\n(Frame N-1 & Frame N)"]
    Hist --> FG{"Frame Gen 2×–5× / Adaptativo?"}
    FG -- "NVIDIA OFA (RTX)" --> NvOf["Hardware OFA D3D11\n(nvofapi64.dll 4×4 S10.5)"]
    FG -- "HLSL Qualidade / Leve" --> Pyr["Pirâmides de Luminância\n(1/4 ou 1/8 R16_Float)"]
    Pyr --> Cut["Deteção Scene-Cut\n(1×1, erro após compensação)"]
    Pyr --> Flow["Optical Flow nos dois sentidos\n(Coarse -> Refine -> Smooth)"]
    NvOf --> Proj["Projeção do movimento\npara o instante t"]
    Flow --> Proj
    Proj --> Warp["Interpolação Compensada\n+ Oclusões + Proteção Anti-HUD"]
    Cut --> Warp
    Warp --> Scale["Scaler GPU\n(FSR 1.0 / NIS / Bicubic / Bilinear / Integer / Nearest)"]
    FG -- "Não / Frame Real" --> Scale
    Scale --> RCAS["Nitidez AMD RCAS\n(Opcional 0–100%)"]
    RCAS --> HUD["HUD Direct2D / DirectWrite\n(FPS & Escala)"]
    HUD --> Swap["DXGI FlipDiscard SwapChain\n(Overlay Click-Through)"]
```

## Isolamento do Overlay (Zero Loop de Feedback)

A janela de apresentação (`OverlayWindow` + `DirectCompositionHost`) combina três mecanismos nativos do Win32 / DWM:
1. **`WS_EX_NOREDIRECTIONBITMAP | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOPMOST`**: todos os cliques de rato e entradas de teclado atravessam o *overlay* diretamente para o jogo por baixo sem nunca roubar o foco, mantendo suporte a Hardware Independent Flip / MPO via DirectComposition.
2. **`SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)`**: instrui o compositor DWM a excluir o *overlay* de qualquer sessão `Windows.Graphics.Capture`, impedindo o efeito de "espelho infinito".
3. **`MaximumFrameLatency = 2` + `DXGI_SWAP_EFFECT_FLIP_DISCARD` + `AllowTearing`**: minimiza a latência de apresentação e permite taxas de atualização variáveis (VRR / FreeSync / G-Sync) quando o VSync está desligado.

## Cadência Temporal da Geração de Frames (2×–5× e Adaptativo)

Quando o modo **2×–5×** ou **Adaptativo (Alvo de FPS)** está ativo e um novo frame `F_n` chega no instante `T`:
1. O motor calcula uma única vez por par `(F_{n-1}, F_n)` a métrica de corte de cena (`PSSceneCut`, 1×1) e os campos de movimento suavizados, um ancorado em cada frame. O corte é avaliado pelo erro que sobra depois de compensar o movimento, em relação ao de imagens sem ligação (`>= 0.4`, ou `0.24` nos motores HLSL), pelo que câmaras rápidas não contam como corte. Só contam as zonas que mudaram, para a página parada à volta de um vídeo não esconder os cortes dele. Se detetar corte de cena, salta para o frame real mais próximo sem *ghosting*.
2. Nos modos fixos (**2×–5×**), o `FixedFramePacer` agenda sub-frames igualmente espaçados (`t = k / mult`) numa linha temporal suavizada que segue o jogo, em vez de recomeçar a cada chegada.
3. No modo **Adaptativo**, o `AdaptiveFramePacer` mantém um relógio contínuo de fase (`1 / targetFps`) entre frames reais consecutivos, calculando os instantes fracionários exatos `t ∈ [0, 1]` para manter os FPS alvo mesmo quando `Δt` oscila. Se a taxa nativa já igualar ou superar o alvo, apresenta diretamente o frame real sem interpolar.
4. Se o jogo pausar ou exibir uma imagem estática, o último frame apresentado no ecrã é sempre o frame **real** `F_n` sem artefactos.
5. Com o cursor visível, o Windows entrega capturas extra por cada movimento do rato ou animação da página; o `RepeatedFrameFilter` ignora as que não trazem um frame novo do jogo ou vídeo, pelo que o primeiro valor do HUD são os FPS originais.
6. Com VSync e geração de frames, os frames são apresentados sem *tearing* mas sem esperar pelo ecrã, para não atrasar a captura.

## Estrutura de Pastas

- `src/FutureFrame/Capture/` — Interop COM/WinRT (`IGraphicsCaptureItemInterop`, `IDirect3DDxgiInterfaceAccess`), `WindowCapture` e `WindowEnumerator`.
- `src/FutureFrame/Core/` — Modelos imutáveis (`RenderSettings`), geometria (`ScalingMath`), parsing de `Hotkey`, contadores `FpsCounter` / `FrameIntervalEstimator`, `AdaptiveFramePacer`, `FixedFramePacer`, localização PT/EN (`Localization`) e persistência JSON (`SettingsStore`).
- `src/FutureFrame/Interop/` — P/Invokes Win32, DWM, WinMM e Magnification API (`Native`).
- `src/FutureFrame/Rendering/` — `GpuContext`, `RenderTexture`, `Scaler`, `NisResources` / `NisCoefficients`, `FrameInterpolator`, `NvidiaOpticalFlow`, `RepeatedFrameFilter`, `HudRenderer`, `DirectCompositionHost` e `OverlayWindow`.
- `src/FutureFrame/Services/` — `ScalingSession` (thread de renderização dedicada), `GlobalHotkeyService`, `CursorGuard`, `AutoScaleWatcher` e `TrayIconService`.
- `src/FutureFrame/Shaders/` — Shaders HLSL (`Common.hlsl`, `Scale.hlsl`, `Fsr.hlsl`, `Nis.hlsl`, `FrameGen.hlsl`) embutidos no binário.
- `src/FutureFrame/ViewModels/` & `Themes/` — Interface WPF MVVM com tema escuro responsivo.
- `tests/FutureFrame.Tests/` — Testes unitários, testes de GPU em D3D11 WARP e testes de integração.
