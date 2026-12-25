# Configurações

A tela **Configurações** (`Ctrl+,`) reúne todas as preferências do aplicativo em uma página inicial com busca e **11 seções** (além do atalho **Preferências do gerenciador de pacotes**, que abre **Gerenciadores de pacotes**).

| Seção | O que você ajusta |
| --- | --- |
| **Preferências gerais** | Idioma (`pt-BR` / `en`, aplicado ao reiniciar), atualização automática do aplicativo (incluindo pré-releases, instalar quando ocioso e notas de versão), ocultar nome de usuário nos logs, tamanho máximo de cada log ativo (**1** a **100** MB, padrão **5** MB; aplicado ao reiniciar), quantidade de logs rotacionados mantidos (**0** a **10**, padrão **1**), importar/exportar configurações e redefinir o app. |
| **Preferências da interface** | Tema (**Claro**, **Escuro** ou **Seguir o esquema de cores do sistema**), fonte do Windows, página inicial, modo e ordem da barra lateral, renderização por software sem GPU, rodar em segundo plano, ícone na bandeja, atalho para aplicativos de inicialização do Windows, ícones/ilustrações, limpar cache de ícones e selecionar atualizações por padrão. |
| **Preferências de notificação** | Ativar ou desligar alertas e escolher por tipo: atualizações disponíveis, falha, sucesso e **Mostrar uma notificação silenciosa quando operações começarem**. |
| **Direitos de administrador e outras configurações perigosas** | Tempo da permissão elevada em cache (uma vez por lote — expira em **5 minutos** após a última operação — ou até fechar o app), botão para liberar a permissão agora, proibir qualquer elevação e liberar argumentos personalizados, comandos pré/pós, executáveis personalizados e importação desses campos em coleções. |
| **Preferências de operações de pacotes** | Origem e escopo padrão, operações em paralelo (**1**, **2**, **3**, **4**, **5**, **6**, **8**, **10**, **15** ou **20**; padrão **1**), limpar operações bem-sucedidas após **5 segundos**, forçar encerramento de processos, pasta e padrão de nome de instaladores baixados, expansão de `%VARIÁVEL%` e botões **Gerenciar atalhos** (área de trabalho) e **Gerenciar atalhos do menu Iniciar**. |
| **Preferências da atualização de pacotes** | Atalho para **Manutenção agendada**, atualizar automaticamente (todos ou apenas marcados), intervalo (**1** a **720** horas, padrão **24** h), lista de ignorados, **Idade mínima das atualizações** (**Sem mínimo**, `1`, `3`, `7`, `14`, `30` dias ou **Personalizado...** de **0** a **365** dias) e **Avisar quando o endereço do instalador mudar (somente WinGet)**. |
| **Manutenção agendada** | Tarefas no Agendador de Tarefas do Windows (repetição, horário de início, ação se perdido, executar agora), restrições para conexão limitada/bateria/economia de bateria e fechamento automático (veja [Manutenção agendada](../manutencao/manutencao-agendada.md)). |
| **Backup do pacote** | Atalho para **Conta**, até **3 slots** em **Backup em Gist Secreto**, **Backup de pacote local** periódico ou manual, pasta, nome personalizado (até **100** caracteres), arquivo separado com data/hora e **Número máximo de backups locais mantidos** (**0** a **1000**; **0** mantém todos; opções rápidas `5`, `10`, `25`, `50` ou **Personalizado...**) (veja [Backup e sincronização](../manutencao/backup-e-sincronizacao.md)). |
| **Extensões** | Ligar ou desligar as 7 extensões opcionais: **Windows Update**, **Drivers**, **Agent Skills**, **Repositórios Git**, **Provisionamento**, **LAN** e **Office**. |
| **Configurações de conexão com a internet** | Proxy personalizado (**`http://`**, **`https://`**, **`socks4://`** ou **`socks5://`**, sem usuário/senha na URL) com usuário (até **256** caracteres) e senha protegida pelo Windows, busca de instaladores na rede local (LAN) antes da internet e espera opcional pela conexão antes de listar pacotes (até **30 segundos**). |
| **Configurações experimentais e opções de desenvolvedor** | Exibir versão na barra de título, **Permitir que outros programas consultem o app aberto** (`winprovision app`), remover limite de **1 minuto** por provedor nas listagens, endereço customizado da base de ícones/capturas, otimização de CPU em segundo plano, verificação de integridade das ferramentas ao iniciar e reinstalar pacotes já presentes em coleções em lote. |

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
