# Documentação de desenvolvimento — WinProvision Store

Guias técnicos para quem mantém, audita ou contribui com o código do **WinProvision Store** (versão `2.0.0`; licença **MIT**).

Para regras de contribuição e validação antes de abrir pull request, consulte [.github/CONTRIBUTING.md](../../.github/CONTRIBUTING.md) e [AGENTS.md](../../AGENTS.md).

## Base técnica

| Documento | Conteúdo |
| --- | --- |
| [arquitetura.md](arquitetura.md) | Camadas da solução, projetos `.csproj`/`.wixproj`, regras de isolamento modular, contratos, elevação e localização. |
| [desempenho-e-recursos.md](desempenho-e-recursos.md) | Compilação NativeAOT, streaming de processos, caches limitados, locks determinísticos, eficiência em ociosidade e medição de footprint. |
| [compilacao-e-distribuicao.md](compilacao-e-distribuicao.md) | Pré-requisitos, build, testes, auditoria do repositório, publicação NativeAOT, MSI/Burn (WiX 5), Windows Sandbox e fluxos de release/WinGet. |

## Pacotes

| Documento | Conteúdo |
| --- | --- |
| [pacotes/motores-e-tools.md](pacotes/motores-e-tools.md) | Internals dos 7 motores, desinstalação ARP, limpeza de sobras e pasta `Tools/`. |
| [pacotes/installer-packages.md](pacotes/installer-packages.md) | Feeds locais/UNC/HTTPS, `FeedIndexWriter`, manifesto lateral `.json` e política em 4 níveis. |
| [pacotes/pacotes-offline.md](pacotes/pacotes-offline.md) | Estrutura interna do `.zip` offline, validação SHA-256, dependências e fases. |

## Plataforma

| Documento | Conteúdo |
| --- | --- |
| [plataforma/configuracoes-logs-e-notificacoes.md](plataforma/configuracoes-logs-e-notificacoes.md) | `Platform.Settings` (DPAPI), `Platform.Logs`, `Platform.Notifications`, `InstallOptions` e `Localization`. |
| [plataforma/agendador-e-autoatualizacao.md](plataforma/agendador-e-autoatualizacao.md) | `Platform.Scheduler` (zero-daemon, `BackgroundEfficiencyGuard`) e `Platform.AutoUpdate`. |
| [plataforma/nuvem-e-github.md](plataforma/nuvem-e-github.md) | `Platform.GitHubAuth`, `Platform.CloudBackup` (3 Gists/rollback) e `Platform.CloudSync` (`SyncPaths`). |
| [plataforma/icones-e-interface.md](plataforma/icones-e-interface.md) | `Platform.Icons` (`BoundedIconCache`), `CanvasAssetCache`, `ManagerHealth` e `Leftovers`. |

## Provisionamento

| Documento | Conteúdo |
| --- | --- |
| [provisionamento/perfis-e-fases.md](provisionamento/perfis-e-fases.md) | `Provisioning.Profile` (schema v3 e validação estrita). |
| [provisionamento/unattend-e-midia.md](provisionamento/unattend-e-midia.md) | `Provisioning.Unattend` (passes, `LabConfig`, anti-XXE, primeiro logon) e mídia WinPE própria. |
| [contexto-provisionamento.md](contexto-provisionamento.md) | Objetivo, decisões e estado do trabalho de provisionamento, para retomar em outra conversa. |

## Office

| Documento | Conteúdo |
| --- | --- |
| [office/odt-e-remocao.md](office/odt-e-remocao.md) | `Provisioning.Office`: `OdtProvisioner`, `OfficeConfigurationBuilder` (anti-XXE), `OfficeInventory` e remoção em 2 camadas (`GetHelpCmd`). |

## Extensões

| Documento | Conteúdo |
| --- | --- |
| [extensoes/distribuicao-lan.md](extensoes/distribuicao-lan.md) | `Platform.LanDistribution` (LocalSend v2, multicast, PIN, *path traversal*, `ILanPeerCache`). |
| [extensoes/git-e-agent-skills.md](extensoes/git-e-agent-skills.md) | `Extensions.GitRepositories` (`GitBranchCleanup`) e `Extensions.AgentSkills` (junções, presets, plugins). |
| [extensoes/windows-update-e-drivers.md](extensoes/windows-update-e-drivers.md) | `Extensions.WindowsUpdate` e `Extensions.Drivers` (WUA, PnP, `oem*.inf` e `DiRollbackDriver`). |

Para o índice geral da documentação (incluindo guias de uso), volte para [docs/README.md](../README.md).
