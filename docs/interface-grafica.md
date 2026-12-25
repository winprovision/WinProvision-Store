# Guia da Interface Gráfica (`WinProvision.Gui.exe`)

O **`WinProvision.Gui.exe`** é a interface desktop do **WinProvision Store** (versão `2.0.0`), construída com **Avalonia 12.2.1** e tema **Fluent**, com suporte nativo ao efeito **Mica** no Windows 11, temas **claro**, **escuro** e **automático** (seguindo o sistema), e localização em **Português do Brasil (`pt-BR`)** e **Inglês (`en`)**.

> Para o uso por linha de comando, consulte [uso/cli/referencia-cli.md](uso/cli/referencia-cli.md). Para provisionamento e geração de `autounattend.xml`, consulte [provisionamento-e-unattend.md](provisionamento-e-unattend.md). Para implantação do Office, consulte [office.md](office.md). Para fontes próprias e pacotes offline, consulte [installer-packages-e-offline.md](installer-packages-e-offline.md). Para backup, agendador, LAN e extensões, consulte [plataforma-e-extensoes.md](plataforma-e-extensoes.md).

---

## Recursos globais do shell

A janela principal reúne os recursos de navegação, operação contínua e eficiência de hardware:

- **Instância única**: abrir o aplicativo novamente traz a janela existente para primeiro plano (ou encaminha links de protocolo recebidos).
- **Modo bandeja e segundo plano**: opção de manter o **WinProvision Store** em execução na bandeja do sistema ao fechar a janela, com menu rápido e reabertura imediata.
- **Barra lateral flexível**: recolhível ou ancorável, com **reordenação de itens por arrastar e soltar** (também disponível no menu **Mais**), fixação de páginas opcionais/extensões via menu de contexto e botão para restaurar a ordem padrão.
- **Busca global contextual**: atalho rápido que direciona o foco para a busca da página ativa (ou para a pesquisa de pacotes).
- **Indicador de progresso na barra de tarefas**: exibe o avanço consolidado do lote de operações diretamente no ícone da barra de tarefas do Windows.
- **Painel inferior de operações em tempo real**:
  - Fila paralela configurável entre **1 e 20** operações simultâneas (`1`, `2`, `3`, `4`, `5`, `6`, `8`, `10`, `15`, `20`).
  - Reordenação de itens pendentes com **Executar agora**, **A seguir** e **Por último**.
  - Cancelamento individual, repetição de operação falhada e **repetição após reinício**.
  - Banner de **reinício pendente** quando um instalador retorna código `3010`.
  - Opção para **desligar ou reiniciar o computador ao concluir** a fila.
  - Limpeza automática opcional de operações bem-sucedidas após 5 segundos.
- **Links de protocolo `winprovision://`**: registrados pelo instalador MSI (`winprovision://package?...`) para abrir diretamente os detalhes de um pacote no aplicativo.
- **Detalhes e opções de instalação por pacote**: janela modal com metadados, ilustrações/capturas de tela sob demanda, versão, escopo, argumentos personalizados, comandos pré/pós-instalação e marcação para atualização automática.
- **Política automática de renderização GPU/software**: antes da inicialização do Avalonia, o módulo `RenderingPolicy` consulta o **DXGI** (`CreateDXGIFactory1` / `IDXGIAdapter1`). Caso o Windows não possua GPU de hardware (por exemplo, máquinas virtuais ou adaptador *Microsoft Basic Render Driver*), a renderização alterna automaticamente para software (configurável em **Configurações → Interface**).
- **Eficiência de memória e CPU em ociosidade**: coleta conservadora de memória (`System.GC.ConserveMemory=9`) e opção de ativar o modo de eficiência **EcoQoS** quando a janela está minimizada e sem operações em andamento.

---

## Páginas principais

### Descobrir

Central de pesquisa e descoberta de aplicativos em todos os provedores configurados.

- **Busca paralela** em todos os motores habilitados (WinGet, Microsoft Store, Chocolatey, PowerShell 5.1, PowerShell 7, Installer Packages e Catálogo WinProvision).
- **Árvore de fontes** na lateral interna para filtrar resultados por provedor ou fonte específica.
- Abertura da janela de **detalhes**, **opções de instalação** personalizadas, **download do instalador**, visualização/cópia do **comando manual** e cópia do **link `winprovision://`**.

### Atualizações

Monitoramento e aplicação de novas versões dos pacotes instalados.

- **Contador dinâmico** na barra lateral indicando o total de atualizações disponíveis.
- Exibição de **data de lançamento** e **filtro de idade mínima** (configurável entre dias predefinidos ou valor personalizado de `0` a `365` dias).
- Opções para **ignorar ou pausar versões** e pacotes específicos.
- **Aviso de mudança de host do instalador** (WinGet): compara o endereço de origem da versão instalada com o da nova versão e evita a instalação automática quando há divergência.
- Suporte a **instalação automática** (todos ou somente pacotes marcados nas opções de instalação).

### Instalados

Inventário consolidado de todos os aplicativos gerenciados e ferramentas de manutenção local.

- Listagem unificada por provedor com busca instantânea, **reinstalação** e **desinstalação**.
- **Limpeza seletiva de sobras** após desinstalação (pastas, atalhos e entradas residuais detectadas).
- Gestão dedicada de **atalhos da Área de Trabalho** e **pastas do Menu Iniciar**.
- **Exportação da lista em CSV** para auditoria ou documentação.

### Coleções

Criação, edição e compartilhamento de listas de pacotes e kits offline.

- Abertura e gravação nos formatos **`.ubundle`** e **JSON do `winget`**.
- **Carregamento dos pacotes instalados** diretamente na coleção atual.
- **Relatório de segurança** antes da execução de coleções importadas (sinalizando argumentos personalizados ou comandos pré/pós-instalação).
- **Geração de script de instalação** a partir da coleção.
- **Exportação e instalação de pacote offline `.zip`** com verificação de integridade SHA-256 (veja [installer-packages-e-offline.md](installer-packages-e-offline.md)).

### Gerenciadores

Painel central de administração dos motores de pacotes.

- Indicadores de **saúde e disponibilidade** de cada provedor, **diagnóstico** detalhado e ação de **reparo / bootstrap**.
- Gerenciamento de **fontes** (listar, adicionar, remover e restaurar).
- Configuração de **executáveis personalizados** (sujeita à liberação em **Configurações → Administrador**) e **opções por provedor**, incluindo configurações específicas do **WinGet**.

### Conta

Autenticação integrada ao GitHub para recursos de nuvem.

- Login via **GitHub OAuth Device Flow** (sem necessidade de tokens manuais).
- Armazenamento seguro da sessão protegido por **Windows DPAPI**, vinculado exclusivamente ao usuário atual do Windows.
- Habilita o backup em até 3 Gists secretos e a sincronização de dados na conta do usuário.

### Mais

Hub de navegação complementar, histórico, diagnóstico e informações do produto.

- **Atalhos para páginas ocultas da barra lateral** e extensões habilitadas, com suporte a reordenação por arrastar e soltar.
- **Histórico de operações**: dividido em abas separadas para **Pacotes** e **Provisionamento**, permitindo inspecionar status, versão, fonte, data e log completo de cada execução.
- **Logs**: visualização estruturada por fonte e nível, além de **exportação em arquivo `.zip`**.
- **Verificação de atualização** do próprio **WinProvision Store** e botão **Sair**.
- Janela **Sobre**: organizada em abas (**Sobre**, **Notas de versão** com cache local e **Licenças de terceiros**), contendo versão instalada, links oficiais (`https://winprovisionstore.com.br` e `https://github.com/winprovision/WinProvision-Store`) e aviso de licenciamento MIT.

---

## Hub de Configurações (12 páginas)

Acessível pela barra lateral ou pelo menu **Mais**, organizado em 12 seções:

| Página | Principais opções |
| --- | --- |
| **Geral** | Idioma (`pt-BR` / `en`, aplicado ao reiniciar), autoatualização do aplicativo (incluindo pré-lançamentos, atualização em ociosidade e notas de versão), ocultação do nome de usuário nos logs, tamanho máximo (`1–100 MB`) e rotação (`0–10`) de logs, importação/exportação e restauração de configurações. |
| **Interface** | Tema (claro, escuro ou automático), fonte do Windows, página inicial, modo e ordem do menu de navegação, renderização automática por software (DXGI), execução em segundo plano e ícone na bandeja, inicialização automática com o Windows, ícones, ilustrações e limpeza do cache de ícones. |
| **Notificações** | Chave geral e filtros por evento: atualizações disponíveis, falhas, conclusão com sucesso e início silencioso de operações (respeitando tela cheia/modo apresentação e silenciamento por gerenciador). |
| **Administrador** | Cache de elevação UAC por lote (expira após 5 minutos) ou por sessão, botão para liberar permissão salva, proibição total de elevação e políticas de segurança para argumentos personalizados, comandos pré/pós-instalação, caminhos de executáveis e importação desses campos em coleções. |
| **Operações** | Fonte e escopo padrão, concorrência da fila paralela (`1` a `20`), limpeza automática após 5 s, encerramento forçado de processos bloqueadores, pasta e padrão de nome de instaladores baixados, expansão de variáveis `%VARIAVEL%` e gestão de atalhos da Área de Trabalho e do Menu Iniciar. |
| **Atualizações** | Atualização automática de pacotes (todos ou somente marcados), intervalo (`1–720 h`), lista de pacotes ignorados, idade mínima de atualização (padrão ou `0–365` dias) e aviso de mudança de host do instalador (WinGet). |
| **Agendador** | Configuração das tarefas nativas no Agendador de Tarefas do Windows (frequência, intervalo, dias da semana, horário, execução perdida e execução imediata), além de restrições para conexão limitada, bateria, economia de bateria e fechamento automático ao concluir. |
| **Backup** | Gerenciamento da conta GitHub, até 3 slots de backup em Gists secretos (criar, atualizar, restaurar, excluir e escolher escopo), backup local periódico ou manual, pasta personalizada, nome de arquivo, carimbo de data/hora e retenção máxima. |
| **Gerenciadores** | Atalho direto para a página de saúde, diagnóstico, fontes, reparo e preferências de cada motor de pacotes. |
| **Extensões** | Ativação ou desativação das 7 extensões opcionais do aplicativo. |
| **Internet** | Proxy personalizado (`http://` ou `socks5://`) com autenticação protegida por usuário do Windows, busca de instaladores na rede local (LAN com SHA-256) antes da internet e espera opcional de até 30 s pela conexão antes de listar pacotes. |
| **Experimentais** | Versão na barra de título, API em segundo plano para consulta local (`winprovision app status`), remoção do limite de 1 minuto para listagens, endereço personalizado do banco de ícones/capturas, modo de eficiência de CPU (**EcoQoS**), verificação de integridade SHA-256 de `Tools/` ao iniciar e reinstalação de pacotes já presentes em lotes de coleções. |

---

## Extensões opcionais (7)

Ativáveis individualmente em **Configurações → Extensões**. Cada extensão habilitada aparece no menu **Mais** e pode ser fixada na barra lateral com o botão direito:

1. **Windows Update**: pesquisa e instalação de atualizações do sistema oferecidas pela Microsoft.
2. **Drivers**: pesquisa e instalação de atualizações de drivers disponíveis via Windows Update.
3. **Agent Skills**: descoberta e gerenciamento de habilidades e plugins para agentes de codificação.
4. **Repositórios Git**: manutenção de clones Git locais, atualização e limpeza de *worktrees* e branches residuais.
5. **Provisionamento**: geração guiada de `autounattend.xml` e aplicação de perfis declarativos de configuração e pacotes (veja [provisionamento-e-unattend.md](provisionamento-e-unattend.md)).
6. **LAN**: descoberta de pares e envio/recebimento de instaladores na rede local via protocolo LocalSend v2 (veja [plataforma-e-extensoes.md](plataforma-e-extensoes.md)).
7. **Office**: instalação configurável, download offline, geração de `configuration.xml` e remoção completa do Microsoft Office via ODT (veja [office.md](office.md)).

---

## Catálogo de ícones e pré-visualização da barra de tarefas

- **Ícones semânticos (`Platform.Icons`)**: todos os controles da interface referenciam ícones vetoriais padronizados (Microsoft Fluent UI System Icons, MIT) via manifestos e recursos embutidos em `Assets/Icons/`.
- **Cache limitado de ícones (`BoundedIconCache`)**: os ícones de pacotes baixados (WinGet / Microsoft Store) são armazenados em disco com nomes derivados do **SHA-256** da chave, gravação atômica por arquivo `.part-*`, limite padrão de **2 MB por entrada** e teto total de **50 MB** com remoção automática **LRU** (menos usados recentemente). A limpeza manual fica em **Configurações → Interface → Cache de ícones**.
- **Pré-visualização da barra de tarefas**: na extensão de **Provisionamento**, a pré-visualização interativa da barra de tarefas carrega ativos sob demanda com cache local em disco e mantém **fallback vetorial offline** quando não há conexão com a internet.
