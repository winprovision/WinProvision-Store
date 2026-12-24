# Histórico de alterações

Todas as mudanças relevantes do **WinProvision Store** são documentadas neste arquivo.

O formato segue [Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/) e o versionamento segue [Semantic Versioning](https://semver.org/lang/pt-BR/).

## [Não publicado]

### Adicionado

- **Installer packages**: novo gerenciador para instaladores `.exe` e `.msi` próprios, publicados numa pasta (local ou de rede) ou num servidor https. Pesquisa, instala, atualiza e desinstala como os demais; exige assinatura digital válida, salvo na fonte em que você permitir o contrário. `winprovision pkg-index <pasta>` gera o índice para publicar por https. Detalhes em `docs/45-INSTALLER-PACKAGES.md`.

- **Links de pacotes**: "Copiar link" gera `winprovision://package?...`; abrir o link mostra os detalhes do pacote no app, sem instalar nada. O protocolo é registrado pelo instalador MSI.

- **API em segundo plano** (Configurações → Experimentais, desligada por padrão): `winprovision app status|updates|show` consulta o app aberto por um canal local restrito ao mesmo usuário, sem abrir porta de rede.

- **Opções do WinGet**: em Gerenciadores → WinGet, passam a funcionar "forçar a pasta de instalação nas atualizações", "baixar o manifesto completo junto com o instalador" e o número de tentativas até parar de oferecer uma atualização que nunca se aplica. Sem a primeira opção, a pasta padrão do gerenciador só vale em instalações novas; pacotes portáteis sempre são atualizados na pasta em que estão.

- **Códigos de saída**: cancelamento, versão já instalada, instalador que recusa administrador e falhas conhecidas passam a ter resultado e mensagem próprios, na CLI do WinGet, na API COM e no desinstalador local.

- **Sobras**: depois de desinstalar pela página Instalados, o app lista pastas, atalhos, serviços e tarefas que restaram e remove só o que você marcar (CLI: `uninstall --leftovers list|remove`).

- **Desinstalação**: reconhece NSIS, InstallShield, Wise e Squirrel; usa o desinstalador registrado quando o do WinGet falha; e só informa sucesso quando o programa sai do registro.

- **Menos pedidos do UAC**: por padrão, um único pedido vale para as operações seguidas (expira após 5 minutos parado); e instaladores que exigem administrador, segundo o manifesto do WinGet, já começam pelo WinProvision Elevator.

- **API COM do WinGet**: no modo Padrão, a listagem de instalados e atualizações e as operações usam a API COM e recorrem ao WinGet CLI em caso de falha; pacotes que exigem administrador são instalados por um processo elevado pelo WinProvision Elevator. Pode ser desativada em Gerenciadores → WinGet.

- **Governança e templates do repositório**: `CHANGELOG.md`, `SECURITY.md`, `PRIVACY.md`, `CODE_OF_CONDUCT.md`, `CONTRIBUTING.md`, `.github/CODEOWNERS`, `.github/dependabot.yml`, `.github/PULL_REQUEST_TEMPLATE.md` e formulários de issues em `.github/ISSUE_TEMPLATE/`.

### Corrigido

- **Provisionamento, depois de formatar**: o `autounattend.xml` e a ISO levam o perfil dentro deles, em vez de apontar para uma pasta do computador que os gerou; exportar o XML não estraga mais o pendrive preparado em seguida; e o app avisa quando falta o instalador do WinProvision na mídia.

- **Provisionamento, ao aplicar**: um perfil em andamento pode ser cancelado; programas já instalados são pulados, sem rodar o instalador de novo; e uma falha de rede não fica valendo até reabrir o app.

- **Provisionamento, instalação do Windows**: idioma, contas, disco e as demais escolhas ficam salvas ao fechar o app, cifradas para o seu usuário; o nome do computador digitado em Instalação vale também para o perfil; ao preparar o pendrive, o app pede o instalador que faltar; e, sem internet no primeiro logon, os programas são instalados quando a rede conectar.

- **Memória**: abrir uma página ou rolar uma lista não deixa mais memória ocupada: ela é devolvida de 10 a 20 segundos depois do último clique, tecla ou rolagem. As listas de pacotes também não criam mais células para colunas ocultas.

- **Colunas das listas**: "Host do instalador", "Tamanho do download" e "Data de lançamento" aparecem ao serem marcadas, ficam salvas e são preenchidas conforme a lista é rolada.

- **Chocolatey**: preparar o gerenciador faz um só pedido ao repositório dele, em vez de seis, que já bastavam para bloquear a rede por uma hora (HTTP 429). Se o bloqueio acontecer, o app explica o motivo e não insiste.

- **Provisionamento, perfis**: cada perfil tem um botão para excluir, que manda os arquivos para a Lixeira; "Ver histórico" abre direto na aba Provisionamento, com as execuções mais recentes.

- **Provisionamento, na tela**: pacotes do Chocolatey são aceitos; um Office que falhou aparece como aviso, não como sucesso; o nome do computador não passa de um perfil para outro; o `configuration.xml` do Office acompanha o perfil exportado e importado; e dados inválidos são apontados antes de preparar o pendrive.

- **`winprovision show` com apps da Microsoft Store**: com `--source msstore`, encontra o app pelo ID do produto em vez de responder que ele não existe.

- **"Selecionar tudo"**: a marca sai quando os itens marcados deixam a lista, e programas que aparecem depois não chegam mais marcados.

- **Reinstalar sem trocar o escopo**: desinstalar e instalar de novo um programa que é só seu não o transforma mais em instalação para todos os usuários, que pedia administrador.

- **Pacotes instalados sempre em dia**: a página recarrega quando termina uma instalação, atualização ou remoção feita em outra página.

- **Contador de selecionados**: o número muda na hora ao marcar ou desmarcar pacotes, inclusive com "Selecionar tudo".

- **Desinstalação sem UAC desnecessário**: o escopo padrão do gerenciador ("todos os usuários") vale só para instalar; programas instalados apenas para você saem sem pedir administrador. E recusar o UAC não faz mais o pedido aparecer de novo.

- **Várias operações ao mesmo tempo**: instalar, atualizar, desinstalar ou baixar uma seleção põe todos os pacotes na fila de uma vez, respeitando o número de operações paralelas escolhido; cada um pode ser cancelado ou reordenado antes de começar.

- **Cancelamentos**: cancelar uma operação não mostra mais o aviso de falha; se o programa já tinha sido removido para ser reinstalado, o app avisa que ele não está mais instalado.

- **Busca no WinGet**: pesquisas com muitos resultados voltam em cerca de 1 segundo, e não mais 30. A busca usa o WinGet CLI, com a API COM de reserva.

- **Ícones de pacotes**: um ícone usado por vários pacotes não falha mais ao ser gravado enquanto está aberto, e aparece também nos detalhes abertos por link.

- **Datas** das listas de pacotes, dos repositórios do Git e dos backups no Gist seguem o idioma do app (24/12/2026, e não 12/24/2026).

- **Leitor de tela**: os itens do menu lateral são anunciados pelo nome da página.

- **Reinstalar** volta a instalar o pacote que já está presente (WinGet, Chocolatey e Microsoft Store); antes informava sucesso sem fazer nada.

- **API COM do WinGet travada**: a consulta passa para o WinGet CLI em 30 segundos, em vez de terminar por tempo esgotado.

- **Atualizações**: o app reaproveita os detalhes de cada versão do WinGet e as datas de lançamento, abrindo bem menos processos `winget`.

- **Descobrir**: a busca consulta todos os gerenciadores ao mesmo tempo; um gerenciador lento não atrasa mais os outros.

- **Detalhes do WinGet**: passam a funcionar com o Windows em qualquer idioma do WinGet (antes, só inglês e português).

- **WinGet CLI**: a listagem não perde mais o pacote cujos textos ocupam toda a largura das colunas.

## [2.0.0] — Em preparação

Reconstrução modular do **WinProvision Store** para Windows (x64 e ARM64), licenciada sob MIT.

### Adicionado

- **Interface gráfica em Avalonia 12**: telas para descoberta, atualizações, pacotes instalados, coleções (`.ubundle` e JSON do `winget`), gerenciadores, histórico/logs, provisionamento, Office, rede LAN, conta GitHub, extensões e configurações, com temas claro/escuro e localização `pt-BR` e `en`.
- **Arquitetura modular compatível com NativeAOT**: bibliotecas isoladas por camada (`Contracts`, `Core`, `Engine.Base`, `Orchestration`, `Composition`, `Providers`, `Platform`, `Extensions`, `Cli`, `Gui`), serialização JSON via source generators (`JsonSerializerContext`), streaming de processos e testes de fronteira em `WinProvision.Architecture.Tests`.
- **Provedores de pacotes e fonte local**: suporte a **WinGet**, **Microsoft Store**, **Chocolatey**, **PowerShell 5.1** e **PowerShell 7**, além da reconciliação local de aplicativos Windows (ARP/MSIX).
- **Provisionamento unificado em 7 etapas**: geração de perfil declarativo e `autounattend.xml` com suporte a WinPE, limpeza de pacotes Appx, ajustes de sistema (`Machine`/`User`), `SetupComplete` e `FirstLogon`.
- **Microsoft Office via ODT**: instalação configurável com Office Deployment Tool oficial, detecção de produtos instalados e remoção completa.
- **Distribuição LAN P2P (LocalSend v2)**: descoberta multicast e transferência local de pacotes/instaladores (desativada por padrão e restrita à rede local).
- **Conta GitHub e sincronização opcional**: autenticação por GitHub OAuth Device Flow com tokens protegidos por Windows DPAPI, backup em Gist secreto (`Platform.CloudBackup`) e sincronização opcional em repositório privado `winprovision-data` (`Platform.CloudSync`).
- **Extensões**: **Drivers**, **Windows Update**, **Repositórios Git** (`Extensions.GitRepositories`) e **Agent Skills** (`Extensions.AgentSkills`).
- **Plataforma e segurança**: elevação centralizada exclusivamente via `WinProvision Elevator` (`IElevationService`), verificação obrigatória de SHA-256 para ferramentas em `Tools/` (`ToolPins.cs` + `tool.json`), self-update via MSI com conferência de SHA-256, redação automática de segredos em logs (`LogSanitizer`), agendador de tarefas, notificações nativas e modo de eficiência em segundo plano.
- **Instalador WiX MSI e CLI no `PATH`**: empacotamento WiX Toolset 5 (`installer/build-msi.ps1`) com a CLI `winprovision` registrada no `PATH`.
