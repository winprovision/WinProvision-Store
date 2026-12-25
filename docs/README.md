# Índice da Documentação (`docs/`)

Este diretório reúne as especificações de arquitetura, CLI, plataforma, interface gráfica, provisionamento e blocos de implantação do **WinProvision.Next**.

> **Nota sobre prefixos repetidos:** os prefixos numéricos `12`, `13` e `35` se repetem em mais de um arquivo por razões históricas (frentes paralelas de especificação). Todos os arquivos foram mantidos com seus nomes originais para preservar o histórico do repositório e referências existentes; em caso de prefixo repetido, a listagem abaixo segue a ordem alfabética do nome do arquivo.

Total de documentos indexados: **45** (excluindo este `README.md`).

| Arquivo | Título |
| --- | --- |
| [01-VISAO-E-BENCHMARK.md](arquitetura/01-VISAO-E-BENCHMARK.md) | 01 — Visão, Premissas e Benchmark com Projetos de Referência |
| [02-ARQUITETURA-MODULAR.md](arquitetura/02-ARQUITETURA-MODULAR.md) | 02 — Arquitetura 100% Modular e Fronteiras |
| [03-RECURSOS-E-PREVISIBILIDADE.md](arquitetura/03-RECURSOS-E-PREVISIBILIDADE.md) | 03 — Engenharia de Baixo Consumo (CPU, RAM, SSD) e Previsibilidade |
| [04-MOTORES-BOOTSTRAP-E-TOOLS.md](arquitetura/04-MOTORES-BOOTSTRAP-E-TOOLS.md) | 04 — Verificação de Motores, Auto-Provisionamento e Pasta `Tools/` |
| [05-ESPECIFICACAO-CLI.md](arquitetura/05-ESPECIFICACAO-CLI.md) | 05 — Especificação da CLI (Estilo `winget` e `store.exe`) |
| [06-PLANO-DE-IMPLANTACAO-BLOCOS.md](planos/06-PLANO-DE-IMPLANTACAO-BLOCOS.md) | 06 — Plano Completo de Implantação por Blocos (Para Execução pelo Claude) |
| [07-BLOCOS-REFINAMENTO.md](blocos/motor/07-BLOCOS-REFINAMENTO.md) | 07 — Blocos de Refinamento Especialista, Correções e Hardening (`BLOCO-15` a `BLOCO-19`) |
| [08-BLOCOS-PLATAFORMA.md](blocos/plataforma/08-BLOCOS-PLATAFORMA.md) | 08 — Módulos de Plataforma: Tarefas, Atualizações, Notificações, Logs, Backup Gist e Configurações (`BLOCO-20` a `BLOCO-25`) |
| [09-BLOCOS-LAN-E-ICONS.md](blocos/plataforma/09-BLOCOS-LAN-E-ICONS.md) | 09 — Distribuição LAN (LocalSend v2) e Catálogo de Ícones Fluent (`BLOCO-26` a `BLOCO-28`) |
| [10-BLOCO-FECHAMENTO-MOTOR.md](blocos/motor/10-BLOCO-FECHAMENTO-MOTOR.md) | 10 — Fechamento do Motor: Auditoria NativeAOT, Footprint e Ajustes Finais (`BLOCO-29`) |
| [11-BLOCOS-GUI-AVALONIA.md](blocos/interface/11-BLOCOS-GUI-AVALONIA.md) | 11 — Interface Gráfica em Avalonia 12: Portabilidade Direta do `UniGetUI.Avalonia` (`BLOCO-31` a `BLOCO-37`) |
| [12-BLOCOS-OFFICE.md](blocos/office/12-BLOCOS-OFFICE.md) | 12 — Extensão Office Configurável via ODT (`BLOCO-85` e `BLOCO-86`) |
| [12-CANVAS-BARRA-TAREFAS-R2.md](blocos/interface/12-CANVAS-BARRA-TAREFAS-R2.md) | 12 — Canvas de Pré-visualização: Barra de Tarefas Realista via R2 |
| [12-PENDENCIAS-BACKEND-DESCOBRIR.md](planos/12-PENDENCIAS-BACKEND-DESCOBRIR.md) | Tela Descobrir: backend ausente ou incompleto em relação ao UniGetUI |
| [13-BLOCO-EXTENSION-SHELL.md](blocos/interface/13-BLOCO-EXTENSION-SHELL.md) | 13 — Molde Único para Páginas de Extensões (`BLOCO-87`) |
| [13-BLOCOS-CONFIGURACOES-EXPERIMENTAIS.md](blocos/interface/13-BLOCOS-CONFIGURACOES-EXPERIMENTAIS.md) | Blocos: ativar as Configurações experimentais e de Internet |
| [14-BLOCOS-PREFERENCIAS-GERAIS.md](blocos/interface/14-BLOCOS-PREFERENCIAS-GERAIS.md) | Preferências gerais — ativação (BLOCO-103 a BLOCO-109) |
| [15-BLOCOS-PREFERENCIAS-ATUALIZACAO.md](blocos/interface/15-BLOCOS-PREFERENCIAS-ATUALIZACAO.md) | Preferências de atualização de pacotes — ativação (BLOCO-121 a BLOCO-124) |
| [16-BLOCOS-AGENT-SKILLS.md](blocos/plataforma/16-BLOCOS-AGENT-SKILLS.md) | 16 — Agent Skills: controle por agente, presets, projetos e fontes locais |
| [17-BLOCOS-LAN-MODULAR.md](blocos/plataforma/17-BLOCOS-LAN-MODULAR.md) | Blocos de Modularização e Hardening do Sistema LAN (`BLOCO-208` a `BLOCO-212`) |
| [18-BLOCOS-GIT-WORKSPACE.md](blocos/plataforma/18-BLOCOS-GIT-WORKSPACE.md) | Blocos do Ambiente Git Modular (`BLOCO-222` a `BLOCO-227`) |
| [19-BLOCOS-GITHUB-OAUTH-E-GIST-BACKUP.md](blocos/plataforma/19-BLOCOS-GITHUB-OAUTH-E-GIST-BACKUP.md) | 19 — Blocos: Login GitHub (OAuth Device Flow) e Backup em Gist Secreto |
| [20-BLOCOS-TELA-CONTA-GITHUB.md](blocos/plataforma/20-BLOCOS-TELA-CONTA-GITHUB.md) | 20 — Blocos: Página Exclusiva "Conta" (GitHub OAuth) |
| [21-BLOCOS-MELHORIAS-CLI.md](blocos/motor/21-BLOCOS-MELHORIAS-CLI.md) | Melhorias na CLI (`WinProvision.Cli`) |
| [22-BLOCOS-OFFICE-ODT.md](blocos/office/22-BLOCOS-OFFICE-ODT.md) | Office no nível do ODT / Office Customization Tool |
| [23-BLOCOS-CORRECOES-OFFICE-ODT.md](blocos/office/23-BLOCOS-CORRECOES-OFFICE-ODT.md) | Correções no Office / ODT |
| [24-BLOCOS-OFFICE-REMOCAO-E-DETECCAO.md](blocos/office/24-BLOCOS-OFFICE-REMOCAO-E-DETECCAO.md) | Office: Detecção detalhada e remoção completa (padrão + GetHelpCmd) |
| [25-BLOCOS-OFFICE-REFATORACAO-UI.md](blocos/office/25-BLOCOS-OFFICE-REFATORACAO-UI.md) | Blocos — Refatoração da UI da Página Office |
| [26-BLOCOS-UNATTEND.md](blocos/provisionamento/26-BLOCOS-UNATTEND.md) | Blocos — Gerador de Arquivo de Resposta (`autounattend.xml`) Zero-Touch |
| [27-BLOCOS-PROVISIONAMENTO-BACKEND.md](blocos/provisionamento/27-BLOCOS-PROVISIONAMENTO-BACKEND.md) | Blocos — Backend de Provisionamento (`Provisioning.Profile`) |
| [28-BLOCOS-PROVISIONAMENTO-UI.md](blocos/provisionamento/28-BLOCOS-PROVISIONAMENTO-UI.md) | Blocos — Interface de Provisionamento (`WinProvision.Gui`) |
| [29-BLOCOS-SYNC-REPOSITORIO-PRIVADO.md](blocos/plataforma/29-BLOCOS-SYNC-REPOSITORIO-PRIVADO.md) | BLOCOS 271–274 — Sincronização automática em repositório privado do GitHub (`winprovision-data`) |
| [30-BLOCOS-PROVISIONAMENTO-OPCOES-E-WALLPAPERS.md](blocos/provisionamento/30-BLOCOS-PROVISIONAMENTO-OPCOES-E-WALLPAPERS.md) | BLOCOS 275–278 — Mais opções de Provisionamento: Barra de tarefas e Wallpapers OEM (R2) |
| [31-BLOCOS-PROVISIONAMENTO-GERAL-PARTE1.md](blocos/provisionamento/31-BLOCOS-PROVISIONAMENTO-GERAL-PARTE1.md) | BLOCOS 279–282 — Configurações de Provisionamento (Parte 1): Ambiente, Explorador, Rede e Sistema |
| [32-BLOCOS-PROVISIONAMENTO-AVANCADO-PARTE2.md](blocos/provisionamento/32-BLOCOS-PROVISIONAMENTO-AVANCADO-PARTE2.md) | BLOCOS 283–286 — Configurações de Provisionamento (Parte 2): Recursos avançados |
| [33-BLOCOS-INSTALADOR-WIX-E-PATH.md](blocos/distribuicao/33-BLOCOS-INSTALADOR-WIX-E-PATH.md) | BLOCOS 287–290 — Instalador WiX Toolset (elegante) + CLI no `PATH` |
| [34-BLOCOS-TESTE-E2E-FIRSTLOGON-VM.md](roteiros/34-BLOCOS-TESTE-E2E-FIRSTLOGON-VM.md) | BLOCOS 301–303 — Teste E2E completo de `FirstLogon` em VM limpa (VMware) |
| [35-BLOCOS-PERFIL-DECLARATIVO-V2.md](blocos/provisionamento/35-BLOCOS-PERFIL-DECLARATIVO-V2.md) | BLOCOS 305–308 — Perfil declarativo v2 (`schemaVersion: 2`) |
| [35-BLOCOS-UI-PROVISIONAMENTO-UNIFICADO.md](blocos/provisionamento/35-BLOCOS-UI-PROVISIONAMENTO-UNIFICADO.md) | BLOCOS 310–315 — Interface Unificada de Provisionamento (`autounattend.xml` + Perfil v2) |
| [36-BLOCOS-UNATTEND-REFINAMENTO-E-MODULARIZACAO.md](blocos/provisionamento/36-BLOCOS-UNATTEND-REFINAMENTO-E-MODULARIZACAO.md) | 36 — Blocos de Refinamento, Correções e Modularização do `Provisioning.Unattend` |
| [37-ROTEIRO-TESTE-VM-UNATTEND.md](roteiros/37-ROTEIRO-TESTE-VM-UNATTEND.md) | Roteiro de teste em VM — `pe.cmd` (BLOCO-333 a 346) |
| [38-BLOCOS-PROVISIONAMENTO-MESCLADO-7-ETAPAS.md](blocos/provisionamento/38-BLOCOS-PROVISIONAMENTO-MESCLADO-7-ETAPAS.md) | BLOCOS 349–356 — Provisionamento Mesclado em 7 Etapas (`autounattend.xml` + Perfil v2) |
| [39-BLOCOS-PROVISIONAMENTO-PREDEFINICOES-ICONES-E-HISTORICO.md](blocos/provisionamento/39-BLOCOS-PROVISIONAMENTO-PREDEFINICOES-ICONES-E-HISTORICO.md) | BLOCOS 358–362 — Pré-definições, Ícones Reais dos Apps e Separação de Histórico/Logs |
| [40-BLOCOS-WINGET-COM-ELEVADO.md](blocos/motor/40-BLOCOS-WINGET-COM-ELEVADO.md) | BLOCOS 381–386 — Instalação pela API COM do WinGet em processo elevado (implementado; VM pendente) |
| [41-BLOCOS-DESINSTALACAO-E-SOBRAS.md](blocos/distribuicao/41-BLOCOS-DESINSTALACAO-E-SOBRAS.md) | BLOCOS 388–394 — Desinstalação por tipo de instalador e limpeza de sobras (planejado) |
| [42-PLANO-CATALOGO-R2-V3.md](planos/42-PLANO-CATALOGO-R2-V3.md) | Catálogo próprio no R2 (v3): decisões, formato e segurança |
| [43-BLOCOS-CATALOGO-R2-V3.md](blocos/distribuicao/43-BLOCOS-CATALOGO-R2-V3.md) | BLOCOS 404–414 — Pipeline Rust, leitura e instalação pelo catálogo (planejado) |
| [44-PENDENCIAS-CATALOGO-V3.md](planos/44-PENDENCIAS-CATALOGO-V3.md) | Pendências, decisões técnicas e roteiro de VM do catálogo v3 |
| [48-BLOCOS-INSTALADORES-NAO-RECONHECIDOS.md](blocos/distribuicao/48-BLOCOS-INSTALADORES-NAO-RECONHECIDOS.md) | Instaladores não reconhecidos: aviso, detectores e índice por hash (BLOCO-458 a 461) |
| [49-BLOCOS-PACOTE-OFFLINE.md](blocos/distribuicao/49-BLOCOS-PACOTE-OFFLINE.md) | Pacote offline em ZIP (BLOCO-463 a 468) |
| [45-INSTALLER-PACKAGES.md](arquitetura/45-INSTALLER-PACKAGES.md) | Installer packages: fontes próprias de `.exe` e `.msi`, manifesto, índice e segurança (BLOCO-429) |
| [46-ROTEIRO-VM-PROVISIONAMENTO-442.md](roteiros/46-ROTEIRO-VM-PROVISIONAMENTO-442.md) | Roteiro de teste em VM do BLOCO-442, com prompt para o Antigravity: primeiro logon sem internet, retomada e tela |
| [47-ROTEIRO-VM-RETESTE-444.md](roteiros/47-ROTEIRO-VM-RETESTE-444.md) | Reteste em VM do BLOCO-444, com prompt para o Antigravity: Chocolatey no primeiro logon e itens da tela que faltaram |
