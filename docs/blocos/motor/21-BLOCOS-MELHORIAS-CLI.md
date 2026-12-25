# Melhorias na CLI (`WinProvision.Cli`)

Objetivo: melhorar ergonomia, consistência, modularidade e robustez da CLI sem quebrar contratos existentes, compatível com NativeAOT e validado por `dotnet test WinProvision.Next.slnx`.

## Regras gerais
- Seguir integralmente `CLAUDE.md`.
- Manter compatibilidade com NativeAOT (zero reflexão dinâmica).
- Preservar os códigos de saída (`0`, `3010`, `1`, `2`, `5`, `130`) e o envelope `--json` existente.
- Um commit por bloco no formato `[BLOCO-XX] Descrição curta`.

---

## [BLOCO-239] Limpeza do parser, `--version`, ajuda por comando e erros em `--json`

**Escopo**
1. Remover a flag morta `pat` de `FlagOptions` em `src/WinProvision.Cli/Parsing/CliParser.cs`.
2. Corrigir as mensagens de erro desatualizadas em `CliParser.cs`:
   - `ValidateArity` do `bootstrap`: incluir `winps` e `pwsh` (alinhado com `BootstrapTargets`).
   - `ValidateArity` do `upgrade <id>`: incluir `winps` e `pwsh`.
3. Adicionar suporte a `--version` / `-v` exibindo a versão do assembly/app (e `--json` opcional se simples).
4. Permitir ajuda contextual: `winprovision <verbo> --help` exibe apenas a seção do verbo (com fallback para `CliHelp.Text` completo se não houver seção).
5. Quando `CliParser.Parse(args)` lançar `CliUsageException` e `args` contiver `--json`, emitir o erro no envelope JSON padrão em vez de texto puro.
6. Garantir cobertura de testes unitários para todos os itens acima em `tests/WinProvision.Cli.Tests` (ou projeto de testes da CLI existente).

**Critério de aceite**
- `dotnet test WinProvision.Next.slnx` passa sem erros.
- `winprovision --version` e `winprovision <verbo> --help` funcionam como esperado.
- `winprovision search --json` (sem consulta) retorna JSON válido com código de saída `2`.

---

## [BLOCO-240] Modularizar `CliRunner.cs` em comandos por domínio

**Escopo**
1. Quebrar `src/WinProvision.Cli/Runtime/CliRunner.cs` (atualmente ~1.232 linhas) em classes pequenas e coesas dentro de `src/WinProvision.Cli/Commands/`:
   - `PackageCommands.cs` (`search`, `show`, `list`, `updates`, `install`, `upgrade`, `uninstall`)
   - `SourceAndBundleCommands.cs` (`source`, `export`, `import`)
   - `BackupCommands.cs` (`backup`)
   - `LanCommands.cs` (`lan`)
   - `OfficeCommands.cs` (`office`)
   - `SystemCommands.cs` (`doctor`, `bootstrap`, `error`, `apply`, `config`, `logs`, `schedule`, `self-update`)
2. Manter `CliRunner.cs` apenas como roteador fino (`Parse` → ajuda/versão → despacho para o handler do domínio).
3. Compartilhar helpers comuns (`Emit`, `EmitOperation`, `ProgressFor`, etc.) em uma classe utilitária/contexto simples (`CliContext.cs`) sem acoplamento desnecessário.
4. Não alterar comportamento nem saída de nenhum comando existente.

**Critério de aceite**
- `CliRunner.cs` fica enxuto (< 150 linhas).
- Nenhum comportamento ou contrato de saída alterado.
- `dotnet test WinProvision.Next.slnx` passa sem erros.

---

## [BLOCO-241] `Ctrl+C` duplo para saída forçada e `completion powershell`

**Escopo**
1. Em `src/WinProvision.Cli/Program.cs`:
   - Primeiro `Ctrl+C`: mantém cancelamento gracioso via `CancellationTokenSource` (exibindo aviso curto no `stderr`).
   - Segundo `Ctrl+C`: permite saída forçada imediata (código `130`), evitando travamento se um processo filho ignorar o cancelamento.
2. Adicionar o verbo `completion` com subcomando `powershell`:
   - `winprovision completion powershell` gera no `stdout` o script de autocompletar (`Register-ArgumentCompleter`) cobrindo os verbos principais, subcomandos e opções comuns da CLI.
   - Registrar `completion` em `CliParser.cs`, `CliHelp.cs` e `CliRunner.cs`.
3. Adicionar testes cobrindo o parsing e a saída básica de `completion powershell`.

**Critério de aceite**
- `winprovision completion powershell` gera script PowerShell válido e sem dependências externas.
- `dotnet test WinProvision.Next.slnx` passa sem erros.
