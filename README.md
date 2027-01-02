# FutureFrame

**Upscaling espacial em GPU (AMD FSR 1.0, NVIDIA NIS, Bicubic, Integer, Bilinear, Nearest) e Geração de Frames 2×–5× ou Adaptativa (Alvo de FPS) com seletor de motor (NVIDIA Optical Flow Accelerator RTX + HLSL Universal) em tempo real para qualquer janela no Windows.**

Inspirado no *Lossless Scaling*, o **FutureFrame** permite correr jogos ou aplicações em modo janela numa resolução mais baixa (ex.: `1280×720` ou `1600×900`) e ampliá-los em ecrã inteiro com nitidez adaptativa e interpolação de frames em Direct3D 11 — sem modificar ficheiros do jogo. Também dá mais fluidez a vídeos, filmes e anime, incluindo no browser.

---

## Funcionalidades

- **Captura de baixa latência (`Windows.Graphics.Capture`)**:
  - Recorte automático da área cliente (remove barra de título e bordas da janela).
  - Desativação automática da borda amarela de captura no Windows 11.
  - Exclusão de captura no *overlay* (`WDA_EXCLUDEFROMCAPTURE`) — zero efeito de espelho infinito.
- **7 Modos de Ampliação em GPU (HLSL Shader Model 5.0)**:
  - **NVIDIA Image Scaling (NIS)** — *upscaler* direcional de 6 taps + nitidez adaptativa (compute shader oficial da NVIDIA, MIT). Funciona em qualquer GPU; suporta até 2× (acima disso usa FSR automaticamente).
  - **AMD FSR 1.0 (EASU + RCAS)** — *upscaling* espacial adaptativo a arestas + filtro de nitidez *Robust Contrast-Adaptive Sharpening* com anti-*ringing*.
  - **Bicubic (Catmull-Rom)** — interpolação bicúbica otimizada de 9 amostras bilineares + RCAS opcional.
  - **Bilinear** — filtragem linear rápida + RCAS opcional.
  - **Integer (Pixel-Perfect)** — múltiplo inteiro exato centrado, ideal para *pixel art*, jogos retro e emuladores.
  - **Nearest Neighbour** — vizinho mais próximo com fator livre.
  - **Desativado (1:1)** — apresenta a janela centrada na resolução nativa (útil para usar apenas geração de frames).
- **Geração de Frames 2×, 3×, 4×, 5× e Adaptativo**:
  - **Adaptativo (Alvo de FPS)**: escolhe um objetivo fixo de FPS (30–560 FPS, ex.: `144`, `180` ou `540 FPS`) e o *pacer* contínuo de fase gera dinamicamente os frames necessários mesmo quando os FPS do jogo oscilam.
  - **Automático (Recomendado)**: deteta e ativa automaticamente o chip dedicado **NVIDIA Optical Flow Accelerator (OFA)** em GPUs RTX 20/30/40/50, ou recua de forma transparente para **HLSL Qualidade** nas restantes GPUs (AMD, Intel, GTX).
  - **NVIDIA OFA (Hardware RTX)**: integra diretamente a API `nvofapi64.dll` (SDK 5.0 Direct3D 11, grelha `4×4`, precisão sub-píxel `S10.5`) com custo quase nulo nos shaders + **proteção anti-HUD estático** para evitar distorção em minimapas, barras de vida e menus.
  - **HLSL Qualidade (AMD, Intel e Anime)**: *Optical Flow* hierárquico universal em GPU (`1/4` e `1/16`) com suavização bilateral (`PSFlowSmooth`) e proteção anti-HUD. Numa RTX, vale a pena experimentá-lo para ver anime.
  - **HLSL Leve (Placas Mais Modestas)**: grelha mais compacta (`1/8` e `1/32`), um pouco mais leve do que o HLSL Qualidade, para portáteis e iGPUs sem RTX. Também protege o HUD.
  - Nos três motores, **deteção automática de cortes de cena (`PSSceneCut`)**, mesmo num vídeo dentro de uma página parada.
  - **Ritmo do vídeo ou jogo preservado**: as capturas extra causadas pelo rato, pela barra de progresso ou por animações da página não contam como frames novos.
  - Suporta **2×** (`60 → 120 FPS`), **3×** (`40 → 120 FPS`), **4×** (`45 → 180 FPS`), **5×** (`48 → 240 FPS`) e **Adaptativo** (`→ 144/180 FPS`), com alternância de motor **em tempo real** e indicação no HUD (`FG 2× OFA` / `FG →180 OFA` / `HLSL-Q` / `HLSL-F`).
- **Perfis por Jogo e Ampliação Automática (*Auto-Scale*)**:
  - Guarda configurações independentes por executável do jogo (ex.: *FSR + FG 2×* num jogo 3D, *Integer* num jogo 2D).
  - A **ampliação automática** deteta automaticamente quando o jogo configurado entra em foco e ativa a ampliação sem precisares de tocar em nada.
- **Ícone junto do relógio (*system tray*)**:
  - Fechar a janela no **X** minimiza o FutureFrame para o ícone junto ao relógio do Windows (mantendo o atalho global e a ampliação automática ativos em segundo plano), com menu rápido (*Abrir*, *Iniciar/Parar*, *Sair*) e opção de iniciar minimizado.
- **Overlay Click-Through & Controlo de Cursor**:
  - Janela `DXGI FlipDiscard` composta via **DirectComposition** *topmost* transparente a eventos de rato/teclado (`WS_EX_NOREDIRECTIONBITMAP | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE`) com suporte a Hardware Independent Flip e VRR/*tearing* quando VSync está desligado.
  - **HUD Direct2D/DirectWrite personalizável** com FPS originais → FPS com a app, **frametime em milissegundos (`ms`)**, algoritmo/escala e escolha de **qualquer um dos 4 cantos do ecrã**.
  - Opções para capturar cursor, confinar o cursor à área do jogo (*Clip Cursor*) e ocultar o cursor nativo com reposição automática garantida (`CursorGuard`).
- **Interface WPF Escura, Idioma PT/EN & Atalho Global**:
  - Alternância de idioma **Português / Inglês (PT/EN)** em tempo real no menu lateral.
  - Modo de contagem decrescente automática (clica em **Ampliar**, alterna para o jogo e o FutureFrame bloqueia na janela em foco) ou seleção direta de janela.
  - Atalho global configurável (por omissão `Ctrl+Alt+S`) para iniciar/parar dentro do jogo.
  - Alterações de algoritmo, nitidez, VSync e HUD aplicadas **em tempo real** sem reiniciar a sessão.

---

## Requisitos

- **Sistema Operativo**: Windows 10 (versão 2004 / build 19041+) ou Windows 11 (x64) — *Windows 11 recomendado para captura sem borda amarela*.
- **GPU**: Qualquer placa gráfica compatível com Direct3D 11 (`Feature Level 11_0+`).
- **SDK para compilar**: [.NET 10 SDK](https://dotnet.microsoft.com/download) (ou superior, com *roll-forward* ativo).

---

## Como Usar

### Abrir a aplicação (3 formas, da mais fácil à mais técnica)

1. **Descarregar o `.exe`** — em [Releases](https://github.com/dlopes02/FutureFrame/releases) descarrega `FutureFrame-win-x64.zip`, extrai e abre `FutureFrame.exe` (autónomo, não precisa de .NET instalado).
2. **Duplo clique em [`FutureFrame.bat`](FutureFrame.bat)** — na primeira vez compila sozinho (precisa do .NET 10 SDK) e depois abre logo.
3. **Linha de comandos:** `dotnet run --project src/FutureFrame -c Release`.

### Utilização

1. No teu jogo, escolhe o modo **Janela (*Windowed*)** e define uma resolução inferior à do teu monitor (por exemplo, `1280×720` num monitor `1920×1080`, ou `1920×1080` num monitor `2560×1440`).
2. Abre o **FutureFrame** e escolhe:
   - **Algoritmo**: `AMD FSR 1.0` para jogos 3D modernos, `Bicúbico` para filmes, séries e anime, ou `Inteiro (Píxeis Exatos)` para jogos 2D / *pixel art*.
   - **Nitidez (RCAS)**: ajusta ao teu gosto (ex.: `50%`).
   - **Geração de Frames**: `2×`–`5×` para multiplicar a taxa de frames, `Adaptativo` para manter um alvo fixo de FPS (30–560 FPS), ou `Desativada` para a menor latência.
3. Ativa a ampliação de uma de duas formas:
   - **Atalho Global (mais prático)**: entra no jogo e prime **`Ctrl+Alt+S`** para ativar (e volta a premir `Ctrl+Alt+S` para parar).
   - **Contagem Decrescente**: clica em **Ampliar em 5s** no FutureFrame e alterna (`Alt+Tab`) para a janela do jogo.

### Dicas para a geração de frames

- **Jogos**: limita os FPS do jogo a um valor que ele aguente sem quebras (ex.: `60` com `3×` ou `90` com `2×` num monitor de 180 Hz). Se preferires deixá-los livres, usa o modo **Adaptativo** com o alvo igual à taxa de atualização do monitor.
- **Jogos com DLSS/FSR Frame Generation**: prefere a do próprio jogo. Nunca uses as duas ao mesmo tempo.
- **Vídeos, filmes e anime**: começa em `3×` com o motor **Automático**. Para anime numa RTX, experimenta o **HLSL Qualidade**.

### Limitações

- **Jogos online com anti-cheat** (ex.: Valorant ou League of Legends): não uses o FutureFrame. Só captura a janela e desenha por cima, sem tocar no jogo, mas não há garantia de que o anti-cheat o aceite.
- **HDR**: não é suportado. Desliga o HDR do Windows enquanto usas a app.
- **Placas AMD**: os motores HLSL são universais, mas ainda não foram testados numa placa AMD real.
- Os frames gerados são estimados a partir da imagem: em movimentos muito rápidos podem aparecer pequenas falhas.

---

## Compilar, Testar e Publicar

```powershell
# Restaurar pacotes NuGet
dotnet restore FutureFrame.slnx

# Compilar em modo Release (win-x64)
dotnet build FutureFrame.slnx -c Release

# Executar os testes unitários, de GPU (D3D11 WARP) e de integração
dotnet test FutureFrame.slnx -c Release

# Gerar executável para distribuição na pasta ./publish
dotnet publish src/FutureFrame/FutureFrame.csproj -c Release -r win-x64 --self-contained false -o publish
```

Para gerar um executável **autónomo (*self-contained*, ficheiro único)** que corre em qualquer PC Windows x64 mesmo sem o .NET instalado:

```powershell
dotnet publish src/FutureFrame/FutureFrame.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish-standalone
```

---

## Arquitetura

Consulta [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) para detalhes sobre o pipeline de shaders HLSL, a cadência temporal de geração de frames 2×–5× e Adaptativa, e o modelo de *threading* Direct3D 11 / DXGI.

---

## Licença

Distribuído sob a licença [MIT](LICENSE). Consulta também [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) para os avisos de direitos de autor do AMD FidelityFX Super Resolution 1.0, NVIDIA Image Scaling, NVIDIA Optical Flow SDK e Vortice.Windows.

> **Nota sobre DLSS:** o DLSS (tal como o DLSS Frame Generation e o FSR 3/4) precisa de vetores de movimento e profundidade fornecidos pelo próprio jogo, por isso não pode ser aplicado a uma janela arbitrária. O NIS é a alternativa da NVIDIA que funciona em qualquer janela.
