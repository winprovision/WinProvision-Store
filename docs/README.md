# Documentação — WinProvision Store

Índice central da documentação técnica e de uso do **WinProvision Store** (versão `2.0.0`, ainda não publicada; licença **MIT**).

## Guias Técnicos e de Produto (`docs/`)

### Arquitetura e Núcleo

| Documento | Descrição |
| --- | --- |
| [desenvolvimento/README.md](desenvolvimento/README.md) | Índice da documentação técnica e de desenvolvimento. |
| [desenvolvimento/arquitetura.md](desenvolvimento/arquitetura.md) | Camadas da solução, projetos por domínio, regras de isolamento modular, contratos padrão, elevação centralizada e localização. |
| [desenvolvimento/desempenho-e-recursos.md](desenvolvimento/desempenho-e-recursos.md) | Compilação NativeAOT, streaming de processos, caches limitados, locks determinísticos, eficiência em ociosidade e medição de footprint. |
| [desenvolvimento/pacotes/motores-e-tools.md](desenvolvimento/pacotes/motores-e-tools.md) | Os 7 motores de pacotes (WinGet, Microsoft Store, Chocolatey, PowerShell 5.1/7, Installer Packages e Catálogo WinProvision), reparo, desinstalação inteligente, limpeza de sobras e pasta `Tools/`. |
| [desenvolvimento/pacotes/installer-packages.md](desenvolvimento/pacotes/installer-packages.md) | Feeds locais, UNC e HTTPS (`.exe`/`.msi`), geração de `index.json`, manifesto lateral e política em 4 níveis. |
| [desenvolvimento/pacotes/pacotes-offline.md](desenvolvimento/pacotes/pacotes-offline.md) | Estrutura interna do `.zip` offline, integridade SHA-256, dependências e execução por fases. |

### Interface e Linha de Comando

| Documento | Descrição |
| --- | --- |
| [uso/README.md](uso/README.md) | Índice dos guias de uso do aplicativo e da linha de comando. |
| [uso/cli/referencia-cli.md](uso/cli/referencia-cli.md) | Referência completa da CLI `winprovision`: comandos, flags, saída `--json`, autocompletar PowerShell, canal local `app` e códigos de saída. |
| [interface-grafica.md](interface-grafica.md) | Guia da interface desktop em Avalonia 12: shell, painel de operações, páginas principais, 12 páginas de Configurações, extensões e recursos visuais. |

### Provisionamento, Office e Distribuição

| Documento | Descrição |
| --- | --- |
| [desenvolvimento/provisionamento/perfis-e-fases.md](desenvolvimento/provisionamento/perfis-e-fases.md) | Perfil declarativo v2, validação estrita, checkpoints e receitas por fase v1 (`SetupComplete` / `FirstLogon`). |
| [desenvolvimento/provisionamento/unattend-e-midia.md](desenvolvimento/provisionamento/unattend-e-midia.md) | Gerador `autounattend.xml`, codificação de senhas, `LabConfig`, `pe.cmd`/WinPE, anti-XXE, mídia e ISO. |
| [desenvolvimento/office/odt-e-remocao.md](desenvolvimento/office/odt-e-remocao.md) | `Provisioning.Office`: `OdtProvisioner`, `OfficeConfigurationBuilder` (anti-XXE), `OfficeInventory` e remoção em 2 camadas (`GetHelpCmd`). |
| [uso/pacotes/descobrir-e-instalar.md](uso/pacotes/descobrir-e-instalar.md) | Busca, filtros, detalhes, opções por pacote, instalação e links `winprovision://`. |
| [uso/pacotes/atualizacoes.md](uso/pacotes/atualizacoes.md) | Atualizar pacotes, ignorar, pular versão, pausar e idade mínima. |
| [uso/pacotes/instalados-e-sobras.md](uso/pacotes/instalados-e-sobras.md) | Inventário, reinstalação, desinstalação, sobras e atalhos. |
| [uso/pacotes/colecoes.md](uso/pacotes/colecoes.md) | Coleções `.ubundle` / JSON, scripts `.ps1` e relatório de segurança. |
| [uso/pacotes/gerenciadores-e-fontes.md](uso/pacotes/gerenciadores-e-fontes.md) | Gerenciadores, integridade, fontes próprias e `pkg-index`. |
| [uso/pacotes/pacotes-offline.md](uso/pacotes/pacotes-offline.md) | Exportar e instalar pacotes `.zip` sem internet. |
| [uso/manutencao/manutencao-agendada.md](uso/manutencao/manutencao-agendada.md) | Agendar tarefas automáticas pelo Agendador de Tarefas do Windows. |
| [uso/manutencao/backup-e-sincronizacao.md](uso/manutencao/backup-e-sincronizacao.md) | Backup local, Gists secretos e nuvem privada. |
| [uso/manutencao/historico-logs-e-diagnostico.md](uso/manutencao/historico-logs-e-diagnostico.md) | Histórico, logs, diagnóstico `.zip`, `doctor`, `error` e `app`. |
| [uso/manutencao/rede-local-lan.md](uso/manutencao/rede-local-lan.md) | Enviar, receber e compartilhar instaladores na rede local (LAN). |
| [uso/extensoes/windows-update.md](uso/extensoes/windows-update.md) | Buscar e instalar atualizações do Windows sob demanda. |
| [uso/extensoes/drivers.md](uso/extensoes/drivers.md) | Atualizar e reverter drivers. |
| [uso/extensoes/repositorios-git.md](uso/extensoes/repositorios-git.md) | Clonar, atualizar, commitar e limpar branches em repositórios Git. |
| [uso/extensoes/agent-skills.md](uso/extensoes/agent-skills.md) | Gerenciar skills, fontes, presets, projetos e plugins de agentes. |
| [uso/provisionamento/perfis-de-provisionamento.md](uso/provisionamento/perfis-de-provisionamento.md) | Assistente em 7 etapas, aplicar/simular perfis e receitas por fase. |
| [uso/provisionamento/instalacao-automatizada-windows.md](uso/provisionamento/instalacao-automatizada-windows.md) | Gerar `autounattend.xml`, presets, pendrive *zero-touch* e `unattend.iso`. |
| [uso/provisionamento/microsoft-office.md](uso/provisionamento/microsoft-office.md) | Instalar, baixar offline, exportar XML e remover o Microsoft Office (ODT). |
| [desenvolvimento/plataforma/configuracoes-logs-e-notificacoes.md](desenvolvimento/plataforma/configuracoes-logs-e-notificacoes.md) | `Platform.Settings` (DPAPI), `Platform.Logs`, `Platform.Notifications`, `InstallOptions` e `Localization`. |
| [desenvolvimento/plataforma/agendador-e-autoatualizacao.md](desenvolvimento/plataforma/agendador-e-autoatualizacao.md) | `Platform.Scheduler` (zero-daemon) e `Platform.AutoUpdate` (ETag, SHA-256, ociosidade). |
| [desenvolvimento/plataforma/nuvem-e-github.md](desenvolvimento/plataforma/nuvem-e-github.md) | `Platform.GitHubAuth`, `Platform.CloudBackup` (3 Gists) e `Platform.CloudSync` (`winprovision-data`). |
| [desenvolvimento/plataforma/icones-e-interface.md](desenvolvimento/plataforma/icones-e-interface.md) | `Platform.Icons`, `CanvasAssetCache`, `ManagerHealth` e `Leftovers`. |
| [desenvolvimento/extensoes/distribuicao-lan.md](desenvolvimento/extensoes/distribuicao-lan.md) | `Platform.LanDistribution`: LocalSend v2, multicast, rotas, PIN, *path traversal* e cache LAN. |
| [desenvolvimento/extensoes/git-e-agent-skills.md](desenvolvimento/extensoes/git-e-agent-skills.md) | `Extensions.GitRepositories` e `Extensions.AgentSkills` (junções, presets, plugins). |
| [desenvolvimento/extensoes/windows-update-e-drivers.md](desenvolvimento/extensoes/windows-update-e-drivers.md) | `Extensions.WindowsUpdate` e `Extensions.Drivers` (WUA, PnP e rollback). |
| [desenvolvimento/compilacao-e-distribuicao.md](desenvolvimento/compilacao-e-distribuicao.md) | Pré-requisitos, build, testes, auditoria do repositório, publicação NativeAOT, instalador MSI (WiX 5), Windows Sandbox e fluxos de release/WinGet. |

## Documentos do Repositório e Referências Auxiliares

| Documento | Descrição |
| --- | --- |
| [README.md](../README.md) | Visão geral do WinProvision Store, instalação, exemplos rápidos e comandos essenciais. |
| [AGENTS.md](../AGENTS.md) | Regras de engenharia, estrutura do repositório e validação, para pessoas e agentes de IA. |
| [CHANGELOG.md](../CHANGELOG.md) | Histórico de versões e novidades da versão `2.0.0`, ainda não publicada. |
| [PRIVACY.md](../PRIVACY.md) | Política de privacidade (zero telemetria, armazenamento local, DPAPI e serviços sob demanda). |
| [SECURITY.md](../.github/SECURITY.md) | Política de segurança, relato de vulnerabilidades e proteções do cliente. |
| [CONTRIBUTING.md](../.github/CONTRIBUTING.md) | Diretrizes para contribuir com código ou documentação. |
| [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md) | Avisos de copyright, licenças de terceiros e conformidade de binários. |
| [installer/README.md](../installer/README.md) | Geração do instalador MSI (WiX 5), registro no `PATH` e testes em Windows Sandbox. |
| [samples/README.md](../samples/README.md) | Exemplo de receita de provisionamento por fases (`workstation-profile.json`). |
| [Tools/README.md](../Tools/README.md) | Regras de organização, licenciamento e verificação SHA-256 dos utilitários em `Tools/`. |
