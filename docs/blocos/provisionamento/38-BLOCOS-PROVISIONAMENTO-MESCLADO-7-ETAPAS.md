# BLOCOS 349–356 — Provisionamento Mesclado em 7 Etapas (`autounattend.xml` + Perfil v2)

> **Referência visual aprovada (10 telas):** `C:\Users\Gabriel\Documents\Imagens\Provisionamento\`
> - `01-perfis.jpg` — Etapa 1: Perfis
> - `02-instalacao.jpg` — Etapa 2: Instalação (`autounattend.xml`)
> - `03-disco-e-winpe.jpg` — Etapa 3: Disco e WinPE (`autounattend.xml`)
> - `04-sistema-e-privacidade.jpg` — Etapa 4: Sistema e Privacidade (`autounattend.xml` + `XML + CLI`)
> - `05-personalizacao.jpg` — Etapa 5: Personalização (`XML + CLI`)
> - `06-software-e-office.jpg` — Etapa 6: Software e Office (`CLI · WinGet`)
> - `07-revisar-e-aplicar.jpg` — Etapa 7: Revisar e Aplicar
> - `08-modal-remover-bloatware.jpg` — Modal: Remover bloatware (aberto na Etapa 4)
> - `09-scripts-de-implantacao.jpg` — Etapa 2 expandida: Scripts de implantação + Avançado (AppLocker / componente XML extra)
> - `10-modal-configurar-office.jpg` — Modal: Configurar Microsoft Office (`CLI · ODT`, aberto na Etapa 6)

## Objetivo

Eliminar a bagunça e a redundância entre `Features/Provisioning` e o `Expander` *"Opções avançadas do autounattend.xml"* (`UnattendAdvancedView.axaml`), consolidando tudo em uma **única jornada linear de 7 etapas** onde cada configuração tem **um único lugar na tela** e **uma única fonte de verdade** no estado.

## Regras obrigatórias

- **Preservar backends separados:** `Provisioning.Profile` (v2), `Provisioning.Unattend` e `Platform.CloudSync` continuam independentes. A mescla acontece na camada de GUI/orquestração de tela (`ProvisioningViewModel` + `UnattendViewModel`).
- **Zero perda funcional:** nenhum controle existente hoje em `UnattendGeneralView`, `UnattendDiskView`, `UnattendAccountsView`, `UnattendAppearanceView`, `UnattendSystemView`, `UnattendAppsView` ou `Provisioning*View` pode ser apagado — o que não ficar na superfície principal vai para *Opções adicionais/avançadas* ou modal.
- **NativeAOT e fronteiras:** manter `<IsAotCompatible>true</IsAotCompatible>`, zero reflexão dinâmica e `WinProvision.Architecture.Tests` verde.
- **Localização:** todas as novas chaves/strings em `src/Languages/pt-BR/strings.json` e `src/Languages/en/strings.json`.
- **Sync automático:** toda edição no perfil continua disparando `Edited()` -> `Persist()` -> `CloudSyncService.NotifyChanged()`.
- **Validação e Git:** rodar `dotnet test WinProvision.Next.slnx` e fazer **um commit por bloco** no formato `[BLOCO-XXX] <título>`.

---

## BLOCO-349 — Shell de 7 etapas, badges de origem e rodapé contextual

**Objetivo:** atualizar o stepper de 6 para **7 etapas** e preparar o rodapé fixo contextual.

- Em `ProvisioningViewModel.Steps.cs`:
  - Trocar `StepCount` de `6` para `7`:
    1. `Perfis` (`ProfilesStep = 0`)
    2. `Instalação` (`InstallStep = 1`)
    3. `Disco e WinPE` (`DiskStep = 2`)
    4. `Sistema e Privacidade` (`SystemStep = 3`)
    5. `Personalização` (`PersonalizationStep = 4`)
    6. `Software e Office` (`SoftwareStep = 5`)
    7. `Revisar e Aplicar` (`ApplyStep = 6`)
  - Expor `IsDiskStep` e ajustar `StepName(int)` / `NextLabel` / `OnStepIndexChanged`.
  - Atualizar `Readiness` para refletir as 5 seções técnicas (`Instalação`, `Disco e WinPE`, `Sistema e Privacidade`, `Personalização`, `Software e Office`).
- Em `ProvisioningPageView.axaml`:
  - Adicionar `<vm:ProvisioningDiskView IsVisible="{Binding IsDiskStep}"/>` na área de conteúdo.
  - Ajustar o rodapé fixo para mostrar ações contextuais além de `Voltar` e `Próximo: ...`:
    - Na Etapa 2: `Prévia XML` e `Importar XML` (ligados a `Unattend.PreviewCommand` e `Unattend.ImportCommand`).
    - Na Etapa 3: `Prévia pe.cmd` (ligado a `Unattend.PreviewPeScriptCommand`, visível quando `Unattend.HasPeScript`).
- Criar estilo reutilizável de badge discreto de origem (`autounattend.xml`, `XML + CLI`, `CLI · WinGet`, `CLI · ODT`) e estilo de linha horizontal tipo *SettingsCard* (ícone + título + subtítulo à esquerda, controle à direita).
- **Testes:** compilar e rodar `dotnet test WinProvision.Next.slnx`.
- **Commit:** `[BLOCO-349] Shell de 7 etapas, badges de origem e rodapé contextual`.

---

## BLOCO-350 — Etapa 1 (`Perfis`) e Etapa 2 (`Instalação` / `autounattend.xml`)

**Objetivo:** implementar `01-perfis.jpg`, `02-instalacao.jpg` e `09-scripts-de-implantacao.jpg`.

- **Etapa 1 (`ProvisioningProfilesView.axaml`):**
  - Reorganizar em largura total (remover a coluna lateral fixa com *Resumo do perfil* redundante com a Etapa 7).
  - Manter o fluxo `ISO oficial → autounattend.xml → FirstLogon → Perfil aplicado`.
  - Exibir banner âmbar quando `_library.Unreadable > 0` (`StatusMessage` ou propriedade dedicada de aviso).
  - Lista de cards **Perfis de provisionamento** com `+ Novo perfil`, `Importar JSON`, resumo compacto em linha (apps, Office, tema, papel de parede) e botão `Selecionar` / `✓ Selecionado`.
  - Card **Sincronização na nuvem** em largura total abaixo dos perfis com status e botão `Sincronizar agora`.
- **Etapa 2 (`ProvisioningInstallView.axaml`):**
  - Remover o card antigo de *Disco e instalação*, *Limpeza inicial* (bloatware/widgets), *BitLocker*, o bloco *O que vai acontecer* e o `Expander` antigo com `UnattendAdvancedView`.
  - Manter `UnattendProblemsView` no topo (exibir alertas relevantes, ex.: conta Admin sem senha definida).
  - Seção **Essencial da imagem** (badge `autounattend.xml`) em linhas horizontais *SettingsCard*:
    1. **Idioma e região**: Idioma + Teclado + Fuso horário na mesma linha.
    2. **Windows e computador**: Edição/arquitetura + Nome do PC (opcional).
    3. **Conta local inicial**: resumo da conta ativa + botão **Gerenciar contas** (abre modal reaproveitando `UnattendAccountsView` / `UnattendAccountEditorView`).
    4. **Rede e OOBE**: seletor de rede/Wi-Fi + toggle **Pular OOBE**.
  - Seção **Opções adicionais** com dois expanders:
    1. **Requisitos e modo offline**: Pular requisitos do Windows 11, Instalar sem internet (`BypassNetwork`), Pasta `$OEM$` (`UseOemFolder`), Chave de produto (opcional) e Ocultar janelas do PowerShell (`HidePowerShell`).
    2. **Scripts de implantação** (badge `autounattend.xml`): abas `Sistema`, `Usuário padrão`, `Primeiro logon`, `Uma vez por usuário`; seletor `PowerShell (.ps1)` / `.cmd`; botão **Inserir WinProvision**; editor de código; checkbox **Reiniciar o Explorador após os scripts**; botão **Copiar script** (**não** duplicar `Prévia XML` aqui, pois ele já está no rodapé da Etapa 2).
       - Dentro/abaixo dele, expander recolhido **Avançado (AppLocker e componente XML extra)** preservando `AppLockerXml`, `ComponentName`, `ComponentPass` e `ComponentXml`.
  - **Importante:** preservar acesso a `Presets` do `UnattendViewModel` (ex.: em um seletor discreto ou menu no cabeçalho da Etapa 2 / *Opções adicionais*) para não perder presets existentes (`Padrão`, `Limpo`, `Corporativo`, `VM`).
- **Testes:** `dotnet test WinProvision.Next.slnx`.
- **Commit:** `[BLOCO-350] Etapas Perfis e Instalação sem duplicação de disco ou abas`.

---

## BLOCO-351 — Etapa 3 (`Disco e WinPE`) dedicada

**Objetivo:** implementar `03-disco-e-winpe.jpg` promovendo `UnattendDiskView` para etapa própria.

- Criar `ProvisioningDiskView.axaml` (e code-behind) ligado a `Unattend` (`UnattendViewModel`).
- Seção **Particionamento e boot** (badge `autounattend.xml`):
  1. **Modo de particionamento**: toggle segmentado `Perguntar` / `Automático` (`PartitionAsk` / `PartitionAutomatic`).
  2. **Layout e disco de destino**: seletor de layout (`GPT (UEFI)` / `MBR (BIOS)`) + seletor/índice do disco (`Disco 0`, etc., visível quando `UsesFixedDisk`).
  3. **Proteções de segurança**: toggle `Somente disco vazio` (`RequireEmptyDisk`).
- Seção **Opções avançadas** com 3 expanders limpos contendo **todos** os controles de `UnattendDiskView.axaml`:
  1. **Modo do Windows PE e partições**: `PeMode`, `AskTargetDisk`, `CompactOs`, `Disable8Dot3`, `PauseBeforePartitioning`, `PauseBeforeReboot`, `SystemPartitionMb`, `RecoveryPartition`, `RecoveryPartitionMb`, `CustomPeScript`.
  2. **Filtros de disco adicionais**: `OnlySataNvmeScsi`, `OnlyFixedDisk`, `CustomDiskpartScript`.
  3. **Drivers do WinPE e arquivo de paginação**: `DriverPathsText`, `PagingMode`, `PagingInitialMb`, `PagingMaximumMb`.
- Manter resumo curto no subtítulo de cada expander (ex.: `Script automático (.cmd) · EFI 300 MB · WinRE 1000 MB`).
- **Testes:** `dotnet test WinProvision.Next.slnx`.
- **Commit:** `[BLOCO-351] Etapa dedicada Disco e WinPE`.

---

## BLOCO-352 — Etapa 4 (`Sistema e Privacidade`) e modal de Bloatware

**Objetivo:** implementar `04-sistema-e-privacidade.jpg` e `08-modal-remover-bloatware.jpg`.

- Atualizar `ProvisioningGeneralView.axaml` (mantendo o nome de arquivo para minimizar churn, ou renomear se preferir — preferível manter para diffs limpos):
  - **Remover** o card de **Explorador de Arquivos** (ele migra para a Etapa 5 no `BLOCO-353`).
  - Seção **Privacidade e limpeza** (badge `autounattend.xml`):
    1. **Privacidade expressa**: segmentado `Desativar todas` / `Ativar todas` / `Perguntar` (`Unattend.Express`).
    2. **Remover bloatware**: resumo `{N} aplicativos selecionados de {Total} disponíveis`, botão **Recomendado** (`Unattend.RecommendedAppsCommand`) e botão **Gerenciar lista** (abre o modal).
    3. **Criptografia automática (BitLocker)**: toggle ligado a `Unattend.PreventDeviceEncryption`.
  - Seção **Sistema e desenvolvimento** (badge `XML + CLI`):
    1. **Caminhos longos (Long Paths)** (`EnableLongPaths`).
    2. **Scripts do PowerShell** (`AllowPowerShellScripts`).
    3. **Plano de energia e DNS** (`PowerPlanIndex` + `DnsIndex` + campos de DNS customizado quando `IsCustomDns`).
  - Seção **Opções avançadas** (3 expanders):
    1. **Ajustes de segurança, Update e Edge**: contagem dinâmica + filtro por categoria (`TweakFilters`) + checkboxes de `Unattend.Tweaks`.
    2. **Teclas de bloqueio e aderência**: `NumLock`, `CapsLock`, `ScrollLock`, `StickyKeys` e `StickyFlags` quando `IsCustomSticky`.
    3. **Recursos avançados do ambiente**: os 4 expanders existentes de `Windows Terminal`, `Variáveis de ambiente`, `Associações de arquivo padrão` e `Unidades de rede`.
- Criar o modal **Remover bloatware** (`08-modal-remover-bloatware.jpg`):
  - Campo `Filtrar aplicativos...`, botões `Recomendado` e `Limpar`, grade de 3 colunas com os apps de `Unattend.Apps`.
  - Legenda discreta: *"Office 365 refere-se apenas ao app pré-instalado (stub/UWP) da ISO, sem conflitar com o Office instalado via ODT na Etapa 6."*
  - Aplicar alterações via `Cancelar` / `Aplicar seleção` (ou manter instantâneo com botão `Concluir` — se usar `Cancelar`, trabalhar sobre uma cópia da lista de IDs selecionados).
- **Testes:** `dotnet test WinProvision.Next.slnx`.
- **Commit:** `[BLOCO-352] Etapa Sistema e Privacidade com modal de bloatware`.

---

## BLOCO-353 — Etapa 5 (`Personalização` — `XML + CLI`) e fonte única

**Objetivo:** implementar `05-personalizacao.jpg` e eliminar divergências entre `Profile` e `UnattendPlan`.

- Em `ProvisioningAppearanceView.axaml`:
  - Badge do cabeçalho: **`XML + CLI`**.
  - Coluna esquerda:
    1. **Tema e cor de destaque** (Claro / Escuro / Sistema, paleta de cores, Transparência).
    2. **Papel de parede** (galeria OEM, imagens próprias, `Escolher imagem`, ajuste, `Bloquear alteração`).
    3. **Barra de tarefas** (Alinhamento, Widgets, Ocultar automaticamente).
    4. **Explorador de Arquivos** — mover de `ProvisioningGeneralView` com os **3 toggles**: `Extensões`, `Arquivos ocultos`, `Abrir em Este Computador`.
    5. **Opções avançadas de aparência** (expander recolhido) preservando:
       - Do `Provisioning`: **Slideshow de papel de parede** (`IsSlideshow`, `IntervalMinutes`, `Shuffle`), **Busca na barra de tarefas** (`SearchIndex`), **Visão de tarefas** (`TaskViewVisible`), **Segundos no relógio** (`ClockSecondsVisible`).
       - Do `UnattendAppearanceView`: **Mostrar Finalizar tarefa** (`EndTask`), **Ícones da barra de tarefas / Remover pins** (`TaskbarIcons`), **Pins do menu Iniciar** (`StartPins`), **Desativar Bing na busca** (`DisableBing`), **Efeitos visuais** (`EffectMode` + `Effects`), **Ícones da área de trabalho** (`CustomizeDesktopIcons` + `DesktopIconItems`) e **Pastas do menu Iniciar** (`CustomizeStartFolders` + `StartFolderItems`).
  - Coluna direita: **Prévia da área de trabalho** (`DesktopPreviewCanvas` + navegação de slides quando `HasSlides`).
- **Fonte única de verdade (ViewModel):**
  - Quando uma propriedade existir tanto no `Profile` quanto no `UnattendPlan` (`Theme`, `LeftTaskbar`/alinhamento, `DisableWidgets`/`WidgetsVisible`, `TaskbarSearch`/`SearchIndex`, `ShowFileExtensions`, `ShowHiddenFiles`, `OpenExplorerToThisPc`), garantir sincronização bidirecional ou projeção única no `ProvisioningViewModel` ao editar e ao carregar um perfil (`Show()`), para que `autounattend.xml` e CLI nunca gerem valores conflitantes.
- **Testes:** adicionar teste unitário validando que alterar Tema/Widgets/Alinhamento/Explorador reflete no estado do perfil **e** no `UnattendPlan` gerado.
- **Commit:** `[BLOCO-353] Etapa Personalização (XML + CLI) com Explorador e fonte única`.

---

## BLOCO-354 — Etapa 6 (`Software e Office`) e modal do Office (`CLI · ODT`)

**Objetivo:** implementar `06-software-e-office.jpg` e `10-modal-configurar-office.jpg`.

- Atualizar `ProvisioningAppsView.axaml`:
  - Cabeçalho da lista **Aplicativos do perfil** com badge `CLI · WinGet`, campo `Filtrar aplicativos...`, botões **`+ Adicionar aplicativo`** e **`Importar coleção`**, e contador `{N} ativados`.
  - Lista de aplicativos mais limpa com ícone do provedor, nome, ID/provedor e toggle.
  - Seção **Produtividade** com card compacto **Microsoft Office**:
    - Subtítulo resumindo a configuração atual (ex.: `Microsoft 365 Apps para empresas · 64 bits · Word, Excel, PowerPoint, Outlook, OneNote`).
    - Botão **Configurar** (abre o modal) + toggle ligar/desligar (`OfficeEnabled`).
- Criar o modal **Configurar Microsoft Office** (`10-modal-configurar-office.jpg`):
  - Badge técnico: **`CLI · ODT`**.
  - Subtítulo: *"Instalação online via Office Deployment Tool (ODT) aplicada pela CLI"*.
  - Abas/segmentado: `Configurar aqui` / `Usar configuration.xml salvo`.
  - Produto, Canal, Idioma, Arquitetura e toggles de **Aplicativos incluídos** (`Word`, `Excel`, `PowerPoint`, `Outlook`, `OneNote`, `Access`, etc., vindos de `OfficeApps`).
  - Rodapé: `Exportar XML`, `Cancelar` e `Salvar configuração`.
- **Testes:** `dotnet test WinProvision.Next.slnx`.
- **Commit:** `[BLOCO-354] Etapa Software e Office com modal de configuração (CLI · ODT)`.

---

## BLOCO-355 — Etapa 7 (`Revisar e Aplicar`)

**Objetivo:** implementar `07-revisar-e-aplicar.jpg`.

- Atualizar `ProvisioningApplyView.axaml`:
  - **Resumo da configuração**: grade de 5 cards (2 colunas) refletindo o estado real das seções:
    1. `Instalação (autounattend.xml)` — edição, arquitetura, idioma, conta local.
    2. `Disco e WinPE` — layout, disco, proteção (`Somente disco vazio`).
    3. `Sistema e Privacidade` — quantidade de bloatwares, BitLocker, Long Paths, etc.
    4. `Personalização` — tema, papel de parede, barra de tarefas.
    5. `Software e Office` — `{N} apps WinGet` + resumo do Office (quando ativo).
  - Aviso contextual âmbar quando houver alerta pendente do `Unattend` (ex.: conta Admin sem senha definida).
  - Seção **Gerar ou aplicar**:
    - Linha principal: `Aplicar neste PC agora` (accent), `Exportar autounattend.xml`, `Preparar pendrive zero-touch`, `Gerar ISO (unattend.iso)`.
    - Linha secundária: `Exportar perfil (JSON)` e `Copiar comando FirstLogon`.
  - Seção **Histórico recente**: manter tabela atual com botão `Exportar logs` e `Ver log` + painel expansível/condicional de log da execução selecionada.
- **Testes:** `dotnet test WinProvision.Next.slnx`.
- **Commit:** `[BLOCO-355] Etapa Revisar e Aplicar com grade de resumo e ações`.

---

## BLOCO-356 — Limpeza, localização, testes e auditoria final

**Objetivo:** fechar a refatoração sem código morto, sem strings soltas e com todos os testes verdes.

- Verificar e remover/desativar apenas código de UI que ficou realmente órfão após a remoção do `Expander` antigo:
  - Revisar `UnattendAdvancedView.axaml` e as sub-views antigas (`UnattendGeneralView`, `UnattendDiskView`, `UnattendAppearanceView`, `UnattendSystemView`, `UnattendAppsView`) — **só remover** as que não tiverem mais nenhuma referência na solution (manter `UnattendProblemsView`, `UnattendAccountsView` / `UnattendAccountEditorView` e `UnattendDialogs` enquanto estiverem em uso).
- Adicionar/atualizar todas as strings usadas nas 7 etapas e 2 modais em:
  - `src/Languages/pt-BR/strings.json`
  - `src/Languages/en/strings.json`
- Garantir que `dotnet test WinProvision.Next.slnx` passa com **0 falhas**, incluindo:
  - `WinProvision.Architecture.Tests` (0 violações de fronteira).
  - Testes de geração/validação do `autounattend.xml` e `Provisioning`.
  - Testes de localização (se houver no repositório).
- Fazer auditoria rápida visual/funcional contra as 10 imagens em `C:\Users\Gabriel\Documents\Imagens\Provisionamento\`.
- **Commit:** `[BLOCO-356] Limpeza de views antigas, localização e validação final das 7 etapas`.
