## Problema e comportamento resultante

Descreva o problema, o comportamento após a mudança e eventuais limitações conhecidas.

## Validação

- [ ] `dotnet test WinProvision.Next.slnx` passou (incluindo `WinProvision.Architecture.Tests` e testes de localização `en` + `pt-BR`).
- [ ] Fronteiras modulares respeitadas (sem referências cruzadas entre submódulos especialistas; elevação apenas via `IElevationService`).
- [ ] Quando aplicável, compatibilidade/publicação **NativeAOT** foi verificada (`JsonSerializerContext` sem reflexão dinâmica).
- [ ] Verificações de integridade (SHA-256 em `ToolPins.cs` / `tool.json` e self-update MSI) e licenças (`THIRD-PARTY-NOTICES.md`) preservadas.
- [ ] Zero segredos, tokens, dados pessoais, caches ou artefatos de compilação incluídos no diff.

Informe os comandos executados e qualquer cenário que não pôde ser validado localmente.
