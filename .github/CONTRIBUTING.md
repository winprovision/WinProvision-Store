# Contribuir com o WinProvision Store

Relate problemas reproduzíveis e proponha alterações com escopo objetivo. Para vulnerabilidades, siga [SECURITY.md](SECURITY.md). Todos os participantes devem respeitar o [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md).

## Pré-requisitos

- **Windows** (`x64` ou `ARM64`).
- **SDK .NET 10** conforme a versão fixada em `global.json`.
- **C# 14**, **Avalonia 12** e **CommunityToolkit.Mvvm** (versões gerenciadas em `Directory.Packages.props`).
- Para publicação **NativeAOT**, Visual Studio com o workload *"Desktop development with C++"*.

## Leitura recomendada

Antes de alterar código ou documentação, consulte:

- [README.md](../README.md) — visão geral do **WinProvision Store**, recursos principais, instalação e comandos essenciais.
- [AGENTS.md](../AGENTS.md) — regras de engenharia, estrutura do repositório, isolamento modular e validação obrigatória.
- [docs/README.md](../docs/README.md) — índice geral da documentação técnica por tema (arquitetura, motores, CLI, GUI, provisionamento, Office, plataforma, offline e distribuição).

## Regras de engenharia

- **Isolamento modular:** submódulos especialistas nunca conhecem ou referenciam outros submódulos ou provedores; apenas o `<Motor>.Orchestrator` coordena seus submódulos. As fronteiras são validadas automaticamente por `WinProvision.Architecture.Tests`.
- **Compatibilidade NativeAOT:** evite reflexão dinâmica. Use `JsonSerializerContext` source-generated para serialização JSON e preserve `<IsAotCompatible>true</IsAotCompatible>` nas bibliotecas.
- **Streaming de processos:** consuma a saída de processos externos linha a linha, sem acumular grandes volumes em memória.
- **Elevação centralizada:** toda execução privilegiada deve passar exclusivamente por `IElevationService` (`WinProvision Elevator`).
- **Localização completa:** mantenha textos de interface em `en` e `pt-BR` sem chaves ausentes; a cobertura é verificada por testes automatizados.
- **Integridade e licenças:** preserve verificações de SHA-256 (`ToolPins.cs` e `tool.json`), atribuições de código adaptado e registros em [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).

## Validação

Antes de abrir um pull request, execute:

```powershell
dotnet test WinProvision.Next.slnx
```

A suíte inclui os testes de arquitetura (`WinProvision.Architecture.Tests`) e de cobertura de localização.

Para validação de repositório e links de documentação, execute também:

```powershell
pwsh -File scripts/ci/Check-Repository.ps1
```

Quando a alteração afetar interoperabilidade, empacotamento ou distribuição, valide a publicação NativeAOT descrita em [docs/desenvolvimento/compilacao-e-distribuicao.md](../docs/desenvolvimento/compilacao-e-distribuicao.md).

## Envio da alteração

Descreva o problema, o comportamento resultante, os comandos executados e eventuais limitações conhecidas. Não inclua credenciais, tokens, dados pessoais, caches ou artefatos de compilação.
