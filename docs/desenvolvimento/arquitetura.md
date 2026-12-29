# Arquitetura

O **WinProvision Store** (versão `2.0.0`; licença MIT) é construído sobre **.NET 10** e **C# 14**, com suporte a **Windows 10 (1809 / build 17763) ou superior** e **Windows 11** na arquitetura **x64** (`win-x64`). Todas as camadas são projetadas para compatibilidade com **NativeAOT**, tipagem forte sem reflexão dinâmica em tempo de execução e fronteiras modulares verificadas automaticamente por testes de arquitetura.

## Princípios de Design

- **Isolamento modular estrito**: cada motor de pacotes e cada serviço de plataforma opera como unidade independente, comunicando-se exclusivamente por contratos compartilhados.
- **Orquestração explícita**: apenas os orquestradores conhecem e coordenam submódulos especialistas.
- **Previsibilidade de recursos**: operações de I/O, processos e serialização são executadas com streaming, limites rígidos de memória e compatibilidade integral com `PublishAot=true`.
- **Elevação centralizada**: privilégios de administrador são solicitados por um único ponto controlado (`IElevationService` / `WinProvision Elevator`).
- **Contratos uniformes**: erros, progresso e resultados atravessam as camadas no mesmo formato tipado.

## Visão Geral das Camadas

```mermaid
flowchart TD
    Apps["Aplicações: WinProvision.Gui (Avalonia 12) e WinProvision.Cli (winprovision.exe)"]
    Comp["WinProvision.Composition (Raiz de composição da interface)"]
    Orch["WinProvision.Orchestration (Coordenador central e fila)"]
    Ext["Extensions (Provisioning, LAN, Offline, Drivers, Git, Windows Update, Agent Skills)"]
    Plat["Platform (13 serviços independentes)"]
    Prov["Providers (7 motores de pacotes / 40 projetos)"]
    Base["WinProvision.Engine.Base e WinProvision.Core"]
    Contracts["WinProvision.Contracts (Contratos, modelos e erros)"]
    Vendor["src/Vendor/Devolutions.AgentSkills (Biblioteca base de skills)"]

    Apps --> Comp
    Apps --> Orch
    Comp --> Ext
    Comp --> Plat
    Comp --> Prov
    Orch --> Prov
    Ext --> Base
    Ext --> Vendor
    Plat --> Base
    Prov --> Base
    Base --> Contracts
```

## Estrutura da Solução

A solução reúne **87 projetos `.csproj`** (76 em `src/` e 11 em `tests/`), além de **1 projeto `.csproj` fora da solução** (`installer/WinProvision.Setup.Ui/WinProvision.Setup.Ui.csproj`, totalizando 88 `.csproj` no repositório) e **2 projetos de instalador WiX (`.wixproj`)** em `installer/`.

### `src/Foundation/` (4 projetos)

| Projeto | Responsabilidade |
| --- | --- |
| `WinProvision.Contracts` | Interfaces públicas, DTOs, modelos de pacotes, opções de instalação, caminhos canônicos da mídia de provisionamento (`ProvisioningMediaLayout`), modelo de `result.json` (`AppCollectionResult`), códigos de erro (`OperationErrorCode`), progresso (`OperationProgress`) e envelopes de resultado (`OperationResult` / `OperationResult<T>`). Não possui referências a outros projetos. |
| `WinProvision.Core` | Utilitários base compartilhados: execução de processos em streaming (`ProcessRunner`), downloads resilientes, acesso ao registro ARP e desinstalação local (`LocalUninstallPlanner`, `LocalUninstaller`), verificação de integridade de ferramentas (`ToolPins`), locks do Windows (`WindowsInstallerLock`, `RestartManagerLockDetector`, `LockingProcessFinder`), controle de eficiência de processo e serviço central de elevação (`WinProvisionElevationService`). Referencia apenas `WinProvision.Contracts`. |
| `WinProvision.Engine.Base` | Infraestrutura comum para motores de pacotes: cache de snapshots com TTL (`SnapshotCache<T>`), cliente NuGet leve (`NuGetLiteClient`), instalação de módulos PowerShell e abstrações reutilizáveis. Referencia apenas `WinProvision.Contracts` e `WinProvision.Core`. |
| `WinProvision.Orchestration` | Coordenação transversal entre motores, fila de operações com controle de concorrência (`OperationQueue`), políticas de repetição e persistência de estado (`StuckUpgradeStore`, `PendingRebootStore`, `RetryAfterRestartStore`). |

### `src/Providers/` (40 projetos, 7 provedores)

Cada motor de pacotes segue o padrão de submódulos especialistas (`Interop`, `Bootstrap`, `Catalog`, `Inventory`, `Installer`) coordenados por um `<Motor>.Orchestrator`:

| Provedor | Projetos | Escopo |
| --- | --- | --- |
| **WinGet** | 8 | `Interop`, `Bootstrap`, `Catalog`, `Inventory`, `Installer`, `ComCatalog`, `ComInstaller` e `Orchestrator` (suporte híbrido CLI + COM nativo e `pinget` para contexto `SYSTEM`). |
| **Microsoft Store** | 6 | `Interop`, `Bootstrap`, `Catalog`, `Inventory`, `Installer` e `Orchestrator`. |
| **Chocolatey** | 6 | `Interop`, `Bootstrap`, `Catalog`, `Inventory`, `Installer` e `Orchestrator`. |
| **PowerShell 5.1 (`winps`)** | 6 | `Interop`, `Bootstrap`, `Catalog`, `Inventory`, `Installer` e `Orchestrator`. |
| **PowerShell 7 (`pwsh`)** | 6 | `Interop`, `Bootstrap`, `Catalog`, `Inventory`, `Installer` e `Orchestrator`. |
| **Installer Packages (`installer`)** | 5 | `Interop`, `Catalog`, `Inventory`, `Installer` e `Orchestrator` (feeds HTTP/HTTPS/locais de instaladores diretos). |
| **Catálogo WinProvision (`WinProvisionCatalog`)** | 3 | `Catalog`, `Installer` e `Orchestrator` (catálogo estático v3 assinado em `https://cdn.winprovisionstore.com.br/v3/winget/`). |

### `src/Platform/` (13 serviços)

Serviços de suporte desacoplados, cada um em seu próprio projeto:

- `Platform.Settings` — configurações persistentes e proteção de segredos com DPAPI.
- `Platform.Logs` — registro estruturado e leitura de logs.
- `Platform.ManagerHealth` — diagnóstico de saúde e disponibilidade dos motores (`doctor` / `health`).
- `Platform.Notifications` — notificações do sistema para conclusões e atualizações.
- `Platform.Scheduler` — agendamento sem daemon residente via Agendador de Tarefas do Windows com guarda de eficiência (`BackgroundEfficiencyGuard`).
- `Platform.Leftovers` — inventário e remoção segura de sobras pós-desinstalação.
- `Platform.AutoUpdate` — verificação e aplicação de atualizações do próprio aplicativo.
- `Platform.CloudBackup` — backup e restauração de listas de pacotes via GitHub Gist.
- `Platform.CloudSync` — sincronização de perfis e estado em nuvem.
- `Platform.GitHubAuth` — autenticação via GitHub OAuth Device Flow.
- `Platform.Icons` — catálogo de ícones da interface e cache em disco limitado (`BoundedIconCache`).
- `Platform.Localization` — carregamento dos arquivos de idioma (`en` e `pt-BR`).
- `Platform.InstallOptions` — opções granulares de instalação por pacote e por motor.

### `src/Extensions/` (13 projetos) e `src/Vendor/` (1 projeto)

- **Provisioning** (6 projetos em `src/Extensions/Provisioning/`): `Provisioning.SystemTweaks`, `Provisioning.AppxCleanup`, `Provisioning.Office` (Microsoft Office Deployment Tool — ODT), `Provisioning.Profile`, `Provisioning.Unattend` e `Provisioning.Orchestrator`.
- **Distribuição LAN** (`src/Extensions/Lan/Platform.LanDistribution`): descoberta e transferência de pacotes e perfis na rede local usando o protocolo LocalSend v2.
- **Pacotes Offline** (`Extensions.OfflinePackage`): empacotamento e instalação sem acesso à internet.
- **Windows Update** (`Extensions.WindowsUpdate`): consulta e gerenciamento de atualizações do sistema operacional.
- **WinPE** (`Extensions.WinPe`): detecção e instalação de pré-requisitos do Windows ADK (`10.1.26100.9457`), complemento Windows PE e `oscdimg`; diretório de trabalho com `copype`; `pe.cmd` no `boot.wim` com DISM; cópia da imagem e do answer file para a mídia; ISO com `MakeWinPEMedia`; catálogos oficiais de imagens ESD do Windows 11 (24H2, 25H2 e 26H2) e download com `aria2c`, conferido pelo SHA-256 do catálogo (na 24H2, SHA-1); contratos do modo autônomo (`WinProvision\WinPE\winpe-config.json` e `WinProvision\WinPE\winpe-manifest.json`, com `autounattend.xml` em `WinProvision\Unattend\` e arquivos do app em `WinProvision\App\`), `JsonSerializerContext` NativeAOT, validador de configuração e catálogo de componentes opcionais (`WinPE_OCs`) com resolução de dependências em ordem de instalação; sondagem de discos por IOCTL e seleção determinística dos discos a apagar (só barramentos internos permitidos, aborta em caso de dúvida), com bloqueio de reinstalação repetida; verificação de rede, relógio e proxy antes de alterar discos, download retomável e busca da imagem local; particionamento em plano e execução separados, exclusão seletiva por GUID GPT e preservação da partição temporária em caso de falha (somente UEFI/GPT); backup FFU opcional do disco do Windows; orquestração usada pelo winpe-agent.exe (src/Apps/WinProvision.PeAgent); montagem do boot.wim e preparação da mídia autônoma; criação de pendrive de duas partições (só USB) e de ISO; geração pelo worker elevado (winprovision winpe generate), que trabalha em %ProgramData%\WinProvision-WinPeWork; modos autônomo e interativo, este com perfil opcional da interface (`pe-ui-profile.json`); tela de configuração na página WinPE.
- **Drivers** (`Extensions.Drivers`): inventário e atualização de drivers de hardware.
- **Repositórios Git** (`Extensions.GitRepositories`): gerenciamento de repositórios Git locais e remotos.
- **Agent Skills** (`Extensions.AgentSkills`): gerenciamento e distribuição de skills de agentes, apoiado na biblioteca base em `src/Vendor/Devolutions.AgentSkills`.

### `src/Apps/` (5 projetos)

| Projeto | Artefato | Função |
| --- | --- | --- |
| `WinProvision.Cli` | `winprovision.exe` | Interface de linha de comando NativeAOT, usada por usuários, scripts, agendador e modos de provisionamento (`SetupComplete` / `FirstLogon`). |
| `WinProvision.Composition` | Biblioteca | Raiz de composição (`GuiComposition`) que conecta provedores, serviços de plataforma e extensões (incluindo `Extensions.WinPe`) à interface gráfica. |
| `WinProvision.Gui` | `WinProvision.Gui.exe` | Interface desktop em **Avalonia 12** com compiled bindings, página **WinPE** independente de Provisionamento e publicação NativeAOT conjunta com a CLI. |
| `WinProvision.PeAgent` | `winpe-agent.exe` | Executa a instalação dentro do WinPE; publicado junto com a CLI. |
| `WinProvision.PeUi` | `winpe-ui.exe` | Interface gráfica do WinPE; observa e responde ao `winpe-agent`. |

### `installer/` (2 projetos `.wixproj` e 1 `.csproj`)

- `installer/WinProvision.Installer/WinProvision.Installer.wixproj`: gera o instalador MSI (`WinProvision.Store-2.0.0-x64.msi`) com **WiX Toolset 5.0.2** a partir dos artefatos publicados.
- `installer/WinProvision.Bundle/WinProvision.Bundle.wixproj`: gera o bundle WiX Burn (`WinProvision.Store-2.0.0-x64-Setup.exe`) com interface própria em Avalonia.
- `installer/WinProvision.Setup.Ui/WinProvision.Setup.Ui.csproj`: interface gráfica Avalonia 12 do instalador `Setup.exe` (fora da solução principal).

### `tests/` (11 projetos)

- `WinProvision.Architecture.Tests` — verificação automática das fronteiras modulares e de elevação.
- `WinProvision.Core.Tests` — processos, locks, registro, elevação, downloads e utilitários base.
- `WinProvision.Engine.Tests` — cache, cliente NuGet, orquestração e fila de operações.
- `WinProvision.Providers.Tests` — testes dos sete motores de pacotes.
- `WinProvision.Platform.Tests` — testes dos serviços de plataforma e extensões.
- `WinProvision.Cli.Tests` — parsing de argumentos, contratos de saída JSON e códigos de saída da CLI.
- `WinProvision.Gui.Tests` — view models, políticas de renderização, gerenciamento de ociosidade e fluxos da interface.
- `Provisioning.Profile.Tests` — validação e aplicação de perfis de provisionamento.
- `Provisioning.Unattend.Tests` — geração e validação de arquivos `autounattend.xml`.
- `Extensions.WinPe.Tests` — ambiente ADK/WinPE, geração da mídia, discos, rede, FFU e orquestração do agente, sem tocar em discos reais.
- `WinProvision.Setup.Tests` — lógica e textos da interface do instalador (`installer/WinProvision.Setup.Ui/`), compilados a partir das fontes.

## Regras de Isolamento Modular

As fronteiras entre camadas são validadas continuamente pelo comando `dotnet test WinProvision.Next.slnx`, por meio dos testes em `WinProvision.Architecture.Tests`:

- **`ModularBoundaryTests`**:
  - `WinProvision.Contracts` não pode referenciar nenhum outro projeto.
  - `WinProvision.Core` pode referenciar apenas `WinProvision.Contracts`.
  - `WinProvision.Engine.Base` pode referenciar apenas `WinProvision.Contracts` e `WinProvision.Core`.
  - Submódulos especialistas de um provedor (`Interop`, `Bootstrap`, `Catalog`, `Inventory`, `Installer`) nunca conhecem ou referenciam outros submódulos de negócio nem outros provedores (apenas camadas base e o `Interop` do próprio provedor).
  - Apenas `<Motor>.Orchestrator` orquestra os submódulos do próprio domínio.
  - `WinProvision.Orchestration` referencia exclusivamente as camadas base e os orquestradores dos provedores.
  - Serviços `Platform.*` não se referenciam entre si; qualquer coordenação entre domínios ocorre por contratos em `WinProvision.Contracts` e composição no aplicativo.
  - `WinProvision.Gui` não referencia `src/Providers/*` diretamente; toda a fiação de provedores e serviços fica isolada em `WinProvision.Composition`.
- **`ElevationBoundaryTests`**:
  - Nenhum projeto fora de `WinProvision.Core/Elevation` pode disparar elevação direta via `runas`, manifestos `requireAdministrator`/`highestAvailable` ou invocação avulsa de `gsudo.exe`/`sudo.exe` (com exceção estrita da declaração literal exigida no XML de `ScheduledTaskDefinition.cs`, cujo registro elevado também passa por `IElevationService`).

## Contratos Padrão, Elevação e Localização

- **Resultados e erros**: todas as operações retornam `OperationResult` ou `OperationResult<T>` contendo `OperationStatus`, `OperationErrorCode`, mensagem legível e código nativo opcional (`NativeExitCode`), além de `OperationProgress` para relatórios incrementais de andamento.
- **Elevação centralizada**: o serviço `WinProvisionElevationService` (`IElevationService`) encapsula o utilitário `Tools/gsudo` (`WinProvision Elevator.exe`), gerenciando política de elevação e cache controlado de sessão.
- **Localização**: os recursos de idioma ficam em `src/Languages/<idioma>/` (`en/` e `pt-BR/`), divididos por área (`Common.json` para chaves usadas em mais de uma área, `Shared.json`, `Shell.json`, `Features/` — incluindo `Features/Extensions/` e `Features/Settings/` —, `Modules/` para extensões e `Unmapped.json`), copiados para `Languages/` ao lado dos executáveis e carregados recursivamente por `Platform.Localization`. Chaves novas entram no arquivo da área que as usa (ou em `Common.json` se compartilhadas).
- **Serialização NativeAOT**: toda serialização e desserialização JSON utiliza `JsonSerializerContext` gerado em tempo de compilação (*source generator*), eliminando reflexão dinâmica e preservando compatibilidade com trimming e AOT.

## Documentação Relacionada

- [Motores e Tools](pacotes/motores-e-tools.md)
- [Desempenho e Recursos](desempenho-e-recursos.md)
- [Referência da CLI](../uso/cli/referencia-cli.md)
- [Interface Gráfica](../uso/primeiros-passos/interface-e-navegacao.md)
- [Compilação e Distribuição](compilacao-e-distribuicao.md)
