# Configurações

A tela **Configurações** (`Ctrl+,`) reúne todas as preferências do aplicativo em uma página inicial com busca e **11 seções** (além do atalho direto para **Gerenciadores de pacotes**).

| Seção | O que você ajusta |
| --- | --- |
| **Preferências gerais** | Idioma (`pt-BR` / `en`), atualização automática do aplicativo (incluindo pré-releases, instalar quando ocioso e notas de versão), ocultar nome de usuário nos logs, tamanho e rotação de logs, importar/exportar configurações e redefinir o app. |
| **Preferências da interface** | Tema (claro, escuro ou automático), fonte do Windows, página inicial, modo e ordem da barra lateral, renderização por software sem GPU, rodar em segundo plano, ícone na bandeja, atalho para aplicativos de inicialização do Windows, ícones/ilustrações, limpar cache de ícones e selecionar atualizações por padrão. |
| **Preferências de notificação** | Ativar ou desligar alertas e escolher por tipo: atualizações disponíveis, falha, sucesso e notificação silenciosa ao iniciar. |
| **Direitos de administrador e outras configurações perigosas** | Tempo da permissão elevada em cache (uma vez por lote — expira em 5 minutos — ou até fechar o app), botão para liberar a permissão agora, proibir qualquer elevação e liberar argumentos personalizados, comandos pré/pós, executáveis personalizados e importação desses campos em coleções. |
| **Preferências de operações de pacotes** | Origem e escopo padrão, operações em paralelo (`1` a `20`), limpar bem-sucedidas após 5 s, forçar encerramento de processos, pasta e padrão de nome de instaladores baixados, expansão de `%VARIÁVEL%` e atalho para gerenciar atalhos da Área de Trabalho e do Menu Iniciar. |
| **Preferências da atualização de pacotes** | Atalho para manutenção agendada, atualizar automaticamente (todos ou apenas marcados), intervalo (`1` a `720` horas), lista de ignorados, idade mínima de atualização (`0` a `365` dias) e alerta de mudança de endereço do instalador (WinGet). |
| **Manutenção agendada** | Tarefas no Agendador de Tarefas do Windows (repetição, horário, atraso, executar agora), restrições para conexão limitada/bateria/economia de bateria e fechamento automático (veja [Manutenção agendada](../manutencao/manutencao-agendada.md)). |
| **Backup do pacote** | Atalho para conta GitHub, até 3 slots em Gists secretos, backup local periódico ou manual, pasta, nome, data/hora e limite de cópias (veja [Backup e sincronização](../manutencao/backup-e-sincronizacao.md)). |
| **Extensões** | Ligar ou desligar as 7 extensões opcionais: **Windows Update**, **Drivers**, **Agent Skills**, **Repositórios Git**, **Provisionamento**, **LAN** e **Office**. |
| **Configurações de conexão com a internet** | Proxy personalizado (`http://` ou `socks5://`) com usuário e senha protegidos pelo Windows, busca de instaladores na rede local (LAN) antes da internet e espera opcional pela conexão antes de tarefas de rede (até 30 s). |
| **Configurações experimentais e opções de desenvolvedor** | Exibir versão na barra de título, permitir consulta local por outros programas (`winprovision app`), remover limite de 1 minuto em listagens, endereço customizado da base de ícones/capturas, otimização de CPU em segundo plano, verificação de integridade das ferramentas ao iniciar e reinstalar pacotes já presentes em coleções em lote. |

## Pela linha de comando

```powershell
# Listar todas as chaves ou consultar uma específica
winprovision config list
winprovision config get lan.enabled

# Alterar uma opção
winprovision config set lan.enabled true

# Exportar, importar ou restaurar padrões
winprovision config export .\config.json
winprovision config import .\config.json
winprovision config reset
```

Para todas as opções, consulte a [Referência da CLI](../cli/referencia-cli.md).

## Veja também

- [Interface e navegação](interface-e-navegacao.md)
- [Conta GitHub](conta-github.md)
- [Instalação e atualização](instalacao-e-atualizacao.md)
