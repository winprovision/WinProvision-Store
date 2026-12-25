# Manutenção agendada

O **WinProvision Store** não mantém um serviço escondido rodando o tempo todo para verificar atualizações ou fazer backups. As tarefas recorrentes usam o **Agendador de Tarefas do Windows**, funcionando mesmo com o aplicativo fechado.

## Configurar pela interface

Abra **Configurações → Manutenção agendada** para ativar e personalizar as 5 tarefas exibidas na tela:

- **Verificar atualizações de pacotes**
- **Instalar atualizações disponíveis** (**Todas as atualizações disponíveis** ou **Só os pacotes marcados para atualização automática**, botão **Gerenciar a lista**)
- **Backup local de pacotes**
- **Backup na nuvem** (em Gists secretos do GitHub)
- **Limpar o cache**

Para cada tarefa ativada você pode ajustar:

- **Repetição:** *Ao abrir o app*, *Após cada verificação*, *Em intervalo fixo* (**Verificar a cada**), *Todos os dias* ou *Nos dias selecionados* (**Dias**).
- **Horário de início** e **Se o horário agendado for perdido** (*Executar assim que o computador puder*, *Pular até a próxima ocorrência* ou *Executar dentro de...*).
- **Última execução** e **Próxima execução** (na linha **Executar esta tarefa agora**, botão **Executar agora**).

A seção **Restrições das atualizações automáticas** também permite configurar:

- **Energia e rede:** *Não instalar atualizações automaticamente em conexão limitada*, *Não instalar atualizações automaticamente quando o dispositivo estiver na bateria* e *Não instalar atualizações automaticamente com a economia de bateria ligada*.
- **Fechamento automático:** *Fechar o WinProvision Store quando as atualizações automáticas terminarem*, *Fechar o WinProvision Store quando não houver nada a instalar* e *Fechar mesmo com a janela do WinProvision Store aberta*.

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
