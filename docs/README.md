# Documentação — WinProvision Store

Índice central da documentação técnica e de uso do **WinProvision Store** (versão `2.0.0`, ainda não publicada; licença **MIT**).

## Guias Técnicos e de Produto (`docs/`)

### Arquitetura e Núcleo

| Documento | Descrição |
| --- | --- |
| [desenvolvimento/README.md](desenvolvimento/README.md) | Índice da documentação técnica e de desenvolvimento. |
| [desenvolvimento/arquitetura.md](desenvolvimento/arquitetura.md) | Camadas da solução, projetos por domínio, regras de isolamento modular, contratos padrão, elevação centralizada e localização. |
| [desenvolvimento/desempenho-e-recursos.md](desenvolvimento/desempenho-e-recursos.md) | Compilação NativeAOT, streaming de processos, caches limitados, locks determinísticos, eficiência em ociosidade e medição de footprint. |
| [motores-e-tools.md](motores-e-tools.md) | Os 7 motores de pacotes (WinGet, Microsoft Store, Chocolatey, PowerShell 5.1/7, Installer Packages e Catálogo WinProvision), reparo, desinstalação inteligente, limpeza de sobras e pasta `Tools/`. |

### Interface e Linha de Comando

| Documento | Descrição |
| --- | --- |
| [uso/README.md](uso/README.md) | Índice dos guias de uso do aplicativo e da linha de comando. |
| [uso/cli/referencia-cli.md](uso/cli/referencia-cli.md) | Referência completa da CLI `winprovision`: comandos, flags, saída `--json`, autocompletar PowerShell, canal local `app` e códigos de saída. |
| [interface-grafica.md](interface-grafica.md) | Guia da interface desktop em Avalonia 12: shell, painel de operações, páginas principais, 12 páginas de Configurações, extensões e recursos visuais. |

### Provisionamento, Office e Distribuição

| Documento | Descrição |
| --- | --- |
| [provisionamento-e-unattend.md](provisionamento-e-unattend.md) | Jornada unificada em 7 etapas, perfil declarativo v2, receitas por fase v1 (`SetupComplete` / `FirstLogon`), gerador `autounattend.xml`, ISO e mídia de instalação. |
| [office.md](office.md) | Implantação do Microsoft Office via Office Deployment Tool (ODT), geração de `configuration.xml`, detecção Click-to-Run e remoção em duas camadas. |
| [installer-packages-e-offline.md](installer-packages-e-offline.md) | Fontes próprias `.exe`/`.msi` (pasta local, UNC e HTTPS), política para instaladores não reconhecidos e pacotes offline autônomos em `.zip`. |
| [plataforma-e-extensoes.md](plataforma-e-extensoes.md) | Configurações/DPAPI, logs sanitizados, notificações, agendador sem daemon, autoatualização, conta GitHub, backup/sincronização, LAN (LocalSend v2), Repositórios Git, Agent Skills, Windows Update e Drivers. |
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
