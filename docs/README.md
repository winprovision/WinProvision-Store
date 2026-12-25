# Documentação — WinProvision Store

Índice central da documentação do **WinProvision Store** (versão `2.0.0`, ainda não publicada; licença **MIT**).

## Guias de uso (`docs/uso/`)

Para quem usa o aplicativo desktop e a linha de comando. Veja o índice completo em [uso/README.md](uso/README.md).

- **Primeiros passos:** [instalação e atualização](uso/primeiros-passos/instalacao-e-atualizacao.md) · [interface e navegação](uso/primeiros-passos/interface-e-navegacao.md) · [configurações](uso/primeiros-passos/configuracoes.md) · [conta GitHub](uso/primeiros-passos/conta-github.md)
- **Pacotes:** [descobrir e instalar](uso/pacotes/descobrir-e-instalar.md) · [atualizações](uso/pacotes/atualizacoes.md) · [instalados e sobras](uso/pacotes/instalados-e-sobras.md) · [coleções](uso/pacotes/colecoes.md) · [gerenciadores e fontes](uso/pacotes/gerenciadores-e-fontes.md) · [pacotes offline](uso/pacotes/pacotes-offline.md)
- **Manutenção:** [manutenção agendada](uso/manutencao/manutencao-agendada.md) · [backup e sincronização](uso/manutencao/backup-e-sincronizacao.md) · [histórico, logs e diagnóstico](uso/manutencao/historico-logs-e-diagnostico.md) · [rede local (LAN)](uso/manutencao/rede-local-lan.md)
- **Provisionamento e Office:** [perfis de provisionamento](uso/provisionamento/perfis-de-provisionamento.md) · [instalação automatizada do Windows](uso/provisionamento/instalacao-automatizada-windows.md) · [Microsoft Office (ODT)](uso/provisionamento/microsoft-office.md)
- **Extensões:** [Windows Update](uso/extensoes/windows-update.md) · [Drivers](uso/extensoes/drivers.md) · [Repositórios Git](uso/extensoes/repositorios-git.md) · [Agent Skills](uso/extensoes/agent-skills.md)
- **Linha de comando:** [referência da CLI](uso/cli/referencia-cli.md)

## Documentação de desenvolvimento (`docs/desenvolvimento/`)

Para quem mantém, audita ou contribui com o código. Veja o índice completo em [desenvolvimento/README.md](desenvolvimento/README.md).

- **Base técnica:** [arquitetura](desenvolvimento/arquitetura.md) · [desempenho e recursos](desenvolvimento/desempenho-e-recursos.md) · [compilação e distribuição](desenvolvimento/compilacao-e-distribuicao.md)
- **Pacotes:** [motores e `Tools/`](desenvolvimento/pacotes/motores-e-tools.md) · [Installer Packages](desenvolvimento/pacotes/installer-packages.md) · [pacotes offline](desenvolvimento/pacotes/pacotes-offline.md)
- **Plataforma:** [configurações, logs e notificações](desenvolvimento/plataforma/configuracoes-logs-e-notificacoes.md) · [agendador e autoatualização](desenvolvimento/plataforma/agendador-e-autoatualizacao.md) · [nuvem e GitHub](desenvolvimento/plataforma/nuvem-e-github.md) · [ícones e interface](desenvolvimento/plataforma/icones-e-interface.md)
- **Provisionamento:** [perfis e fases](desenvolvimento/provisionamento/perfis-e-fases.md) · [unattend e mídia](desenvolvimento/provisionamento/unattend-e-midia.md)
- **Office:** [ODT e remoção](desenvolvimento/office/odt-e-remocao.md)
- **Extensões:** [distribuição LAN](desenvolvimento/extensoes/distribuicao-lan.md) · [Git e Agent Skills](desenvolvimento/extensoes/git-e-agent-skills.md) · [Windows Update e Drivers](desenvolvimento/extensoes/windows-update-e-drivers.md)

## Documentos do repositório

| Documento | Descrição |
| --- | --- |
| [README.md](../README.md) | Visão geral do WinProvision Store, instalação, exemplos rápidos e comandos essenciais. |
| [AGENTS.md](../AGENTS.md) | Regras de engenharia, estrutura do repositório e validação, para pessoas e agentes de IA. |
| [CHANGELOG.md](../CHANGELOG.md) | Histórico de versões e novidades da versão `2.0.0`, ainda não publicada. |
| [PRIVACY.md](../PRIVACY.md) | Política de privacidade (zero telemetria, armazenamento local, DPAPI e serviços sob demanda). |
| [SECURITY.md](../.github/SECURITY.md) | Política de segurança, relato de vulnerabilidades e proteções do cliente. |
| [CONTRIBUTING.md](../.github/CONTRIBUTING.md) | Diretrizes para contribuir com código ou documentação. |
| [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md) | Avisos de copyright, licenças de terceiros e conformidade de binários. |
| [installer/README.md](../installer/README.md) | Geração do instalador MSI/Burn (WiX 5), registro no `PATH` e testes em Windows Sandbox. |
| [samples/README.md](../samples/README.md) | Exemplo de receita de provisionamento por fases (`workstation-profile.json`). |
| [Tools/README.md](../Tools/README.md) | Regras de organização, licenciamento e verificação SHA-256 dos utilitários em `Tools/`. |
