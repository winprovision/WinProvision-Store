# Manutenção agendada

O **WinProvision Store** não mantém um serviço escondido rodando o tempo todo para verificar atualizações ou fazer backups. As tarefas recorrentes usam o **Agendador de Tarefas do Windows**, funcionando mesmo com o aplicativo fechado.

## Configurar pela interface

Abra **Configurações → Manutenção agendada** para ativar e personalizar as 5 tarefas exibidas na tela:

- **Verificar atualizações de pacotes**
- **Instalar atualizações disponíveis** (todas ou apenas os pacotes marcados nas opções de instalação)
- **Backup local de pacotes**
- **Backup na nuvem** (em Gists secretos do GitHub)
- **Limpar o cache**

Para cada tarefa ativada você pode ajustar:

- **Repetição:** ao abrir o app, após verificação, a cada intervalo em horas, diariamente ou em dias específicos da semana.
- **Horário** e tolerância de atraso caso o computador esteja desligado na hora prevista.
- **Última e próxima execução** e botão **Executar agora**.

A página também permite definir:

- **Restrições de energia e rede:** evitar atualizações automáticas em conexão limitada, na bateria ou em modo de economia de bateria.
- **Fechamento automático:** encerrar o aplicativo após concluir atualizações automáticas ou quando não houver nada para instalar.

## Pela linha de comando

```powershell
# Listar tarefas suportadas e ver o status
winprovision schedule list
winprovision schedule status CheckUpdates

# Ativar uma tarefa com intervalo de 6 horas (1 a 720)
winprovision schedule enable CheckUpdates --interval 6

# Executar imediatamente ou desativar
winprovision schedule run CheckUpdates --background
winprovision schedule disable CheckUpdates
```

A CLI também reconhece a tarefa `SelfUpdate` (verificação de atualização do próprio aplicativo). Para todas as opções, consulte a [Referência da CLI](../cli/referencia-cli.md).

## Veja também

- [Backup e sincronização](backup-e-sincronizacao.md)
- [Atualizações de software](../pacotes/atualizacoes.md)
