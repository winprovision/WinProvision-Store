# BLOCOS 358–362 — Pré-definições, Ícones Reais dos Apps e Separação de Histórico/Logs

## Objetivo

Eliminar digitação manual propensa a erro no Provisionamento, usar os **ícones reais dos aplicativos** (mesma fonte `PackageIcons.Current` já usada pelo app) em **Aplicativos do perfil** e **Microsoft Office**, e mover o **Histórico recente / Logs de execução** para as áreas dedicadas **Histórico** e **Logs** já existentes no shell.

## Regras obrigatórias

- **Preservar compatibilidade total:** valores personalizados continuam possíveis via opção *"Personalizado"* ou entrada editável — os presets são o caminho rápido e seguro para evitar erros.
- **Reuso da infraestrutura existente:** usar `PackageIcons.Current` (zero downloader paralelo ou ícone duplicado).
- **NativeAOT e fronteiras:** manter `<IsAotCompatible>true</IsAotCompatible>`, zero reflexão dinâmica e `WinProvision.Architecture.Tests` verde.
- **Localização:** todas as novas strings em `src/Languages/pt-BR/strings.json` e `src/Languages/en/strings.json`.
- **Validação e Git:** rodar `dotnet test WinProvision.Next.slnx` e fazer **um commit por bloco** no formato `[BLOCO-XXX] <título>`.

---

## BLOCO-358 — Pré-definições de tamanho de partições (`Disco e WinPE`)

**Objetivo:** evitar que o usuário precise digitar tamanhos em MB para EFI e WinRE.

- Em `ProvisioningDiskView.axaml` (seção *Modo do Windows PE e partições* → *Partições*):
  - **Partição de sistema (EFI)**: `ComboBox` com presets seguros (`100 MB`, `260 MB`, `300 MB (recomendado)`, `512 MB`, `1024 MB`, `Personalizado`). Mostrar `NumericUpDown` apenas quando `Personalizado` estiver selecionado.
  - **Partição de recuperação (WinRE)**: `ComboBox` com presets seguros (`500 MB`, `750 MB`, `1000 MB (recomendado)`, `1500 MB`, `2048 MB`, `Personalizado`). Mostrar `NumericUpDown` apenas quando `Personalizado` estiver selecionado.
  - Se um `UnattendPlan` importado vier com um valor fora da lista, selecionar automaticamente `Personalizado` preservando o número exato.
- Manter os limites e validações do backend `Provisioning.Unattend`.
- **Testes:** adicionar/atualizar teste unitário garantindo mapeamento correto entre preset ↔ MB e fallback para `Personalizado`.
- **Commit:** `[BLOCO-358] Presets de tamanho para partições EFI e WinRE`.

---

## BLOCO-359 — Pré-definições do Perfil do Windows Terminal (`Sistema e Privacidade`)

**Objetivo:** trocar campos de texto livre por escolhas pré-definidas (com opção *Personalizado*).

- Em `ProvisioningGeneralView.axaml` (expander *Perfil do Windows Terminal*) e `ProvisioningViewModel.Advanced.cs`:
  - **Esquema de cores**: `ComboBox` com esquemas nativos/populares do Windows Terminal (`Manter atual`, `Campbell`, `Campbell Powershell`, `One Half Dark`, `One Half Light`, `Solarized Dark`, `Solarized Light`, `Tango Dark`, `Tango Light`, `Vintage`, `Personalizado`). `TextBox` aparece apenas em `Personalizado`.
  - **Fonte**: `ComboBox` com fontes comuns (`Manter atual`, `Cascadia Mono`, `Cascadia Code`, `Consolas`, `JetBrains Mono`, `Fira Code`, `MesloLGS NF`, `Personalizado`). `TextBox` aparece apenas em `Personalizado`.
  - **Tamanho da fonte**: `ComboBox` com tamanhos padrão (`Manter atual`, `10`, `11`, `12 (padrão)`, `13`, `14`, `16`, `18`, `Personalizado`). `NumericUpDown` (`ShowButtonSpinner="False"`) aparece apenas em `Personalizado`.
  - Ao carregar um perfil que contenha valor fora da lista, selecionar automaticamente `Personalizado` preservando o valor salvo.
- **Testes:** validar ida e volta entre presets ↔ valores gravados no perfil e fallback para `Personalizado`.
- **Commit:** `[BLOCO-359] Presets para esquema de cores, fonte e tamanho do Windows Terminal`.

---

## BLOCO-360 — Pré-definições de Associações de Arquivos Padrão

**Objetivo:** evitar que o usuário precise conhecer e digitar `ProgID`s de cabeça.

- Em `ProvisioningGeneralView.axaml` (expander *Associações de arquivos padrão*) e `ProvisioningViewModel.Advanced.cs`:
  - Adicionar um catálogo curado de associações comuns (extensão + nome amigável do app + `ProgID`), por exemplo:
    - `.pdf` → Microsoft Edge (`MSEdgePDF`) / Chrome (`ChromeHTML`) / Firefox (`FirefoxHTML`)
    - `.txt` / `.log` → Bloco de Notas (`txtfilelegacy`) / Notepad++ (`Notepad++_file`) / VS Code (`VSCode.txt`)
    - `.json` / `.xml` / `.md` / `.yml` → VS Code (`VSCode.<ext>`)
    - `.zip` / `.7z` / `.rar` → 7-Zip (`7-Zip.zip`, `7-Zip.7z`, `7-Zip.rar`) / Explorador do Windows
    - `.jpg` / `.png` / `.webp` → Fotos do Windows
    - `.mp4` / `.mkv` / `.mp3` → VLC (`VLC.mp4`, `VLC.mkv`, `VLC.mp3`) / Reprodutor de Mídia
  - Interface em duas formas simples:
    - **Adicionar comum (pré-definido)**: seletor de preset + botão `Adicionar`.
    - **Avançado / personalizado**: campos `Extensão (.txt)` e `ProgID` + botão `Importar XML` (para quem precisa de um ProgID específico).
  - Não duplicar associações para a mesma extensão (substituir ou avisar de forma clara).
- **Testes:** validar adição por preset, entrada personalizada e prevenção de duplicidade.
- **Commit:** `[BLOCO-360] Presets de associações de arquivos padrão sem exigir ProgID manual`.

---

## BLOCO-361 — Ícones reais dos apps em `Aplicativos do perfil` e `Microsoft Office`

**Objetivo:** exibir os ícones reais dos pacotes e dos aplicativos do Office usando a **mesma fonte** que o restante do app (`PackageIcons.Current`).

- **Aplicativos do perfil (`ProvisioningAppsView.axaml` / `ProvisioningViewModel.Apps.cs`):**
  - Substituir o uso exclusivo de `<c:ProviderIcon>` por ícone real carregado via `PackageIcons.Current.LoadAsync(packageRow)` (com `ProviderIcon` como fallback enquanto carrega ou se o ícone não existir no CDN/cache).
  - Manter o carregamento assíncrono, leve e sem travar a UI (respeitando o LRU já implementado em `PackageIcons`).
- **Microsoft Office (`ProvisioningAppsView.axaml`, modal `OfficeConfigureDialog` / `ProvisioningViewModel.Office.cs`):**
  - Carregar os ícones reais do Office (`Word`, `Excel`, `PowerPoint`, `Outlook`, `OneNote`, `Access`, `Publisher`) e o ícone principal do Microsoft Office usando `PackageIcons.Current.LoadFileAsync(...)` (mesmo padrão já usado em `Features/Office/`).
  - Verificar exatamente quais caminhos relativos `Features/Office/` já passa para `PackageIcons.Current.LoadFileAsync` e reaproveitar a mesma constante/mapa (não hardcodar caminhos diferentes).
- **Testes:** garantir que com `PackageIcons.Current == null` (testes/designer) nada quebra e o fallback é exibido normalmente.
- **Commit:** `[BLOCO-361] Ícones reais via PackageIcons em Aplicativos do perfil e Office`.

---

## BLOCO-362 — Mover Histórico recente e Logs de execução para `Histórico` e `Logs`

**Objetivo:** manter histórico e logs nas áreas pertinentes do app, apenas separados por categoria, deixando a Etapa 7 (`Revisar e Aplicar`) mais limpa e focada em revisão/ação.

- **Página `Histórico` (`Features/History/HistoryView.axaml` e `HistoryViewModel.cs`):**
  - Adicionar uma aba **`Provisionamento`** ao lado das abas existentes (`Histórico` / `Log`), listando as execuções do `ProvisioningLog` (data/hora, perfil, duração, status, ações `Ver log`, `Copiar log`, `Exportar logs` e `Executar novamente`).
  - Manter a aba `Histórico` exclusiva para operações de pacotes (WinGet, Store, Chocolatey, PowerShell, etc.).
- **Página `Logs` (`Features/Logs/LogsView.axaml` e `LogsViewModel.cs`):**
  - Garantir que `Sources` (`LogSourceChoice`) inclua/separe claramente a fonte **`Provisionamento`** para visualização sanitizada dos logs de execução e exportação no pacote `.zip` de diagnóstico.
- **Etapa 7 (`ProvisioningApplyView.axaml`):**
  - Remover a tabela pesada de `Histórico recente` e o visualizador inline de log da Etapa 7.
  - No lugar, deixar apenas um **rodapé/link discreto** de resumo da última execução (ex.: `Última execução: 22/12/2026 21:51 · Simulado`) com botões compactos **`Ver histórico`** e **`Ver logs`** que navegam direto para as abas correspondentes do shell.
- **Testes:** `dotnet test WinProvision.Next.slnx` verde (incluindo `WinProvision.Architecture.Tests`).
- **Commit:** `[BLOCO-362] Histórico e Logs de provisionamento separados nas páginas nativas`.
