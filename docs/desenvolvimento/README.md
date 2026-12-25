# Documentação de desenvolvimento — WinProvision Store

Guias técnicos para quem mantém, audita ou contribui com o código do **WinProvision Store** (versão `2.0.0`, ainda não publicada; licença **MIT**).

Para regras de contribuição e validação antes de abrir pull request, consulte [.github/CONTRIBUTING.md](../../.github/CONTRIBUTING.md) e [AGENTS.md](../../AGENTS.md).

## Base técnica

| Documento | Conteúdo |
| --- | --- |
| [arquitetura.md](arquitetura.md) | Camadas da solução, projetos `.csproj`/`.wixproj`, regras de isolamento modular, contratos, elevação e localização. |
| [desempenho-e-recursos.md](desempenho-e-recursos.md) | Compilação NativeAOT, streaming de processos, caches limitados, locks determinísticos, eficiência em ociosidade e medição de footprint. |
| [compilacao-e-distribuicao.md](compilacao-e-distribuicao.md) | Pré-requisitos, build, testes, auditoria do repositório, publicação NativeAOT, MSI/Burn (WiX 5), Windows Sandbox e fluxos de release/WinGet. |

Para o índice geral da documentação (incluindo guias de uso), volte para [docs/README.md](../README.md).
