# Agendador e autoatualização (`Platform.Scheduler`, `Platform.AutoUpdate`)

## Agendador zero-daemon (`Platform.Scheduler`)

- Integração direta com o **Agendador de Tarefas do Windows** sob a pasta `\WinProvision\*`, eliminando qualquer serviço residente em memória.
- Tarefas gerenciadas (`MaintenanceTaskNames`):
  - `CheckUpdates` (intervalo padrão: 24 h)
  - `AutoUpdatePackages` (24 h)
  - `SelfUpdate` (168 h)
  - `CloudBackup` (24 h)
  - `CleanupCache` (168 h)
  - `LocalBackup` (24 h)
- **`BackgroundEfficiencyGuard`**: executado antes de toda tarefa agendada. Aplica modo **EcoQoS** e prioridade `BelowNormal`, adia tarefas pesadas (`SelfUpdate` e `CloudBackup`) quando o computador está na bateria e respeita estados de economia de energia e rede limitada.

## Atualização automática (`Platform.AutoUpdate`)

- **`PackageAutoUpdater`**: verifica e aplica atualizações de pacotes respeitando a lista de atualizações ignoradas e o estado de bloqueio do Windows Installer (MSI).
- **`AppSelfUpdater`**: consulta o feed de GitHub Releases utilizando `ETag` (reduzindo tráfego), exige verificação obrigatória de **SHA-256** do MSI antes da execução e consulta o `IdleSelfUpdateGate` antes e depois do download. A troca de versão só é iniciada quando o sistema está ocioso (`UpdateActivityState.Idle`), agendando `msiexec /i ... /passive /norestart` via `WinProvision Elevator` após o encerramento do aplicativo.

## Referências

- [Guia de uso — Manutenção agendada](../../uso/manutencao/manutencao-agendada.md)
- [Desempenho e recursos](../desempenho-e-recursos.md)
- [Referência da CLI](../../uso/cli/referencia-cli.md)
