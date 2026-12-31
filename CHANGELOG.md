# Histórico de alterações

Todas as mudanças relevantes do **WinProvision Store** são documentadas neste arquivo.

O formato segue [Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/) e o versionamento segue [Semantic Versioning](https://semver.org/lang/pt-BR/).

## [Não lançado]

### Adicionado

- **Tela do primeiro logon:** a mídia WinPE passa a aplicar a pasta do App numa tela cheia, **Preparando seu computador**, com etapas, andamento por item, espera da internet, resumo com falhas e **Tentar de novo**, reinício só pelo botão e aviso para conta não administradora. A retomada usa a mesma tela. Na CLI, é `collection apply --setup-screen`.

### Alterado

- **Uma página de Provisionamento:** **WinPE**, **Unattend** e **App** viram o item **Provisionamento** (`Ctrl+5`), com as abas **Configurações**, **Programas**, **Windows** e **Gerar mídia**. A privacidade expressa e o **Armazenamento** passam para a aba **Windows**; as exportações (`autounattend.xml`, perfil, comando FirstLogon e pasta `WinProvision\App\`) ficam em **Exportações**, na aba **Gerar mídia**. O assistente de configurações fica com 4 etapas, e quem tinha reordenado o menu mantém a posição, e quem vem da 2.0.0 encontra o item na barra lateral (antes era uma extensão em **Mais**).
- **App — só em conta de administrador:** numa conta comum, `collection apply` (e **Aplicar neste PC** da aba **Programas**) não instala nada, mesmo com a senha de outro administrador no UAC, e a retomada fica para o logon de um administrador. Antes, os programas por usuário podiam ir para a conta errada.
- **App — suspensão por inatividade:** `collection apply` pede ao Windows que não suspenda por inatividade enquanto roda (botão de energia e tampa continuam valendo).
- **Mídia WinPE — pasta protegida:** só Administradores e SYSTEM escrevem em `C:\WinProvision`, e, com a pasta `App`, um arquivo de resposta cuja primeira conta (ou a do logon automático) não seja administradora é recusado.
- **Unattend — plano antigo:** `PreventDeviceEncryption` salvo entre os ajustes volta a valer como opção do plano.
- **App — retomada esgotada:** depois de 3 tentativas a retomada para de disparar, mas mantém a cópia da pasta e o estado para uma nova tentativa manual.
- **Perfil — um só UAC:** aplicar um perfil sem elevação pede administrador uma vez para todos os itens de máquina, e não a cada item.
- **Mídia WinPE — primeiro logon interrompido ou sem elevação:** as senhas saem das cópias do arquivo de resposta na inicialização seguinte, e as cópias são apagadas depois do primeiro logon.

### Corrigido

- **Senhas do arquivo de resposta:** todas as cópias em `Windows\Panther` (inclusive `Panther\Unattend\unattend.xml`, gravada pela mídia WinPE) passam a ser limpas no primeiro logon e apagadas no fim dele, também com chave OEM.
- **App — trava de administrador:** sem acesso à trava do `collection apply`, a mensagem pede um terminal elevado em vez de afirmar que há outra execução em andamento.
- **CLI — plano antigo:** `unattend plan` e `generate` com `--plan` avisam quando o plano tem escolhas que saíram do produto.
- **Unattend — prontidão:** um erro em script de implantação deixa de aparecer como **Pronto**.
- **Nuvem privada — imagens do perfil:** a sincronização volta a enviar o papel de parede (e envia a imagem da tela de bloqueio), e não apaga imagens remotas quando há um perfil de formato desconhecido.
- **Provisionamento — faixa do ciclo:** a etapa **Perfis** termina em **Coleção aplicada**, que é o que o primeiro logon faz (antes dizia **Perfil aplicado**).
- **Microsoft Store — instalação nova:** o app espera até cerca de 10 minutos pelo `store.exe` depois do `wsreset` (sem rede, continua desistindo em 30 s) e repete a instalação quando a Store se atualiza no meio dela.
- **App — itens por usuário:** o processo sem elevação processa só o que recebeu, sem repetir o que já falhou no processo principal (a janela mostrava o erro errado).
- **App — retomada sem o pendrive:** a retomada do `collection apply` usa uma cópia local da coleção, então funciona mesmo que o pendrive ou a mídia de origem já tenha sido retirada.
- **Provisionamento — expansor Armazenamento:** abrir um erro `system.paging` expande automaticamente o expansor **Armazenamento** em **Sistema e Privacidade**, deixando os campos de paginação visíveis. Removidas chaves de idioma órfãs de disco/drivers/`Compact OS`.
- **Unattend — `PagingFile = None` no `specialize`:** omitido `/d ""` ao chamar `reg.exe add` no PowerShell 5.1 (que descartava o argumento vazio e travava pedindo confirmação para substituir o valor). Testado no `powershell.exe` 5.1 em chave descartável de `HKCU`.
- **Coleção offline — download do WinGet:** se o `winget download` sem fonte falhar (por exemplo, erro de certificado da Microsoft Store), o download é repetido só na fonte `winget`.
- **Coleções — UTF-8 com BOM:** um `.ubundle` ou JSON do WinGet salvo com BOM (padrão do PowerShell 5.1) deixa de ser recusado como "JSON inválido".
- **App — coleção offline:** `collection apply` instala pacotes do WinGet sem assinatura digital (ex.: 7-Zip), cujo SHA-256 foi conferido com o manifesto na exportação.

### Removido

- **Unattend — `autounattend.xml` só com instalação e OOBE:** saíram do arquivo, da interface e das predefinições a aba de aparência (tema, barra de tarefas, pesquisa, Explorador, menu clássico, Iniciar, ícones, efeitos visuais e ícones fixados na barra), os ajustes de sistema e privacidade (incluindo isolamento de núcleo e teclas Num/Caps/Scroll Lock e de aderência) e a remoção de aplicativos. Aplique-os pelo perfil. **Permitir desinstalar o Microsoft Edge** e **Apagar junções antigas**, que só eram possíveis durante a instalação, saem do produto, inclusive do catálogo de ajustes do perfil (um perfil que os liste é recusado). **Impedir a criptografia automática do dispositivo** continua no `autounattend.xml`, agora junto dos requisitos da instalação, e sai dos ajustes do perfil (um perfil que liste `PreventDeviceEncryption` é recusado).
- **Unattend — predefinição Limpo / Privacidade:** removida, porque gerava o mesmo arquivo que a Padrão; `--preset clean` é recusado como predefinição desconhecida.
- **Unattend — primeiro logon:** o arquivo não procura mais a pasta `WinProvision\App\` nem roda `collection apply` (saiu o botão **Inserir WinProvision**). Com uma mídia da Microsoft, só o Windows é instalado; o aplicativo e o perfil exigem a mídia WinPE própria.
- **Unattend — importação de XML, AppLocker e componentes extras:** saíram o botão **Importar XML**, a opção `--from-xml` da CLI, a política do AppLocker, o componente XML extra e a cópia do plano embutida no XML. `unattend validate` continua e confere só a estrutura do arquivo.
- **Unattend — logon automático:** saiu a opção de não entrar sozinho; com contas locais há sempre um logon automático, e a primeira conta é obrigatoriamente administradora.
- **Perfil — limpeza de temporários:** saíram `system.tempCleanup` e as duas chaves da interface.
- **Perfil — versões anteriores:** `schemaVersion` 1 e 2 são recusados, sem conversão (inclusive a seção `software` vazia).
- **Receitas por fase removidas:** saíram as receitas `schemaVersion: 1`, `winprovision apply --phase` (e `--continue-on-error`), `offline install --phase setup-complete` com o agendamento por `RunOnce`, e os módulos `SystemTweaks` e `AppxCleanup`. `apply` aceita só o perfil declarativo (`schemaVersion: 3`), e `samples/workstation-profile.json` passou para esse formato.
- **Unattend — mídia própria removida:** saíram **Preparar pendrive / pasta zero-touch**, **Gerar ISO (`unattend.iso`)** e o comando `winprovision unattend bundle`. O Unattend gera só o `autounattend.xml`; a mídia é do WinPE e a pasta `WinProvision\App\` é do App.
- **Unattend — sobras de disco removidas:** removidos `UnattendDiskSection` (`DiskAndPe`), `UnattendPeMode`, `UnattendPartitionLayout`, `UnattendRecoveryMode`, `HasPeScript`, `ShowPeScript`, botão `pe.cmd preview` e propriedades órfãs de disco/partições/drivers em `UnattendViewModel`.
- **Unattend — scripts `pe.cmd` e particionamento:** removidos `UnattendPeDiskStage`, `UnattendPeDrivers`, `UnattendPeFinishStage`, `UnattendPeInstallStage`, `UnattendPeMediaStage`, `UnattendPeScript`, `UnattendWinPeMedia`, `UnattendWinPeScriptBuilder` e os testes correspondentes (o particionamento e a aplicação da imagem pertencem ao módulo WinPE).

### Alterado

- **Três módulos na barra lateral:** **WinPE**, **Unattend** (o antigo **Provisionamento**) e **App**. O Unattend deixa de ser uma extensão que se liga e desliga.
- **Página App:** nova. Escolhe uma coleção e, se quiser, um `office.xml`; aplica neste PC (um só pedido de administrador) ou monta a pasta `WinProvision\App\`. O botão **Exportar WinProvision\\App\\** sai da página **Coleção de pacotes**.
- **Perfil só com ajustes:** programas e Microsoft Office saem do perfil de provisionamento; são da coleção de pacotes e do `office.xml`. Um perfil que os lista é recusado, a etapa **Software e Office** deixa o assistente, os três perfis embutidos saem e a exportação da pasta `WinProvision\App\` passa a aceitar um `office.xml`.
- As ferramentas de máquina virtual (VirtualBox, VMware, VirtIO e Parallels) saem do Unattend: quem as instala é o `collection apply`, pela imagem conectada à máquina virtual.
- **Perfil fora do XML:** o perfil e o Office do assistente deixam de ir dentro do `autounattend.xml`, e a tarefa `WinProvision Resume` deixa de ser criada (a retomada é da coleção).
- **Provisionamento — assistente em 6 etapas:** removida a etapa **Disco e WinPE** (`ProvisioningDiskView`). **Desativar nomes de arquivo 8.3** e **Arquivo de paginação** agora ficam no expansor recolhido **Armazenamento** dentro de **Sistema e Privacidade**, e aparecem no cartão **Sistema e Privacidade** da revisão. Erros `system.paging` passam a marcar e navegar para **Sistema e Privacidade** (`UnattendSection.Disk` removido).
- **WinPE — `winpe-config.json` v2:** removidos fuso horário, nomes 8.3, arquivo de paginação (agora exclusivos do Unattend) e a opção `includeWinProvision` (a presença da pasta `WinProvision\App\` basta para copiá-la). O WinPE não aplica mais `/Set-TimeZone`, `fsutil 8dot3name` nem `PagingFiles` na pós-aplicação nem no `boot.wim`.
- **Unattend — sem disco nem imagem:** o `autounattend.xml`, a interface, a CLI (`--ask-disk` removido) e as predefinições não definem mais disco, partições, imagem nem script `pe.cmd` (em uma ISO oficial da Microsoft, o Setup pergunta o disco). Chave de produto, idioma/teclado e desvio de requisitos do Windows 11 (`LabConfig`) permanecem.
- **Unattend — nomes 8.3 e arquivo de paginação:** movidos de `DiskAndPe` para `System` e aplicados pelo próprio `autounattend.xml` no pass `specialize` (inclusive com `PeMode = Native` ou `Interactive`, sem depender de script no WinPE).

### Adicionado

- **App — o primeiro logon aplica tudo:** a pasta `WinProvision\App\` leva também o perfil de Configurações (aba **Programas** e `collection export --profile`), e o `collection apply` aplica Configurações, programas e Office, com 2 novas tentativas por item, sem repetir na retomada o que já foi concluído. `--new-users` faz os ajustes valerem para as contas criadas depois. Avisos terminam com código `4`, a falta de internet é esperada antes de instalar, e um UAC recusado não é pedido de novo.
- **WinPE — WinProvision no Windows novo:** com a pasta `WinProvision\App\` na mídia, o Windows instalado recebe o WinProvision no primeiro logon, aplica a pasta e abre o aplicativo, também sem arquivo de resposta e com chave OEM. A mídia só é gerada se a pasta tiver o MSI, falha na cópia dela agora falha a instalação, e o `SetupComplete.cmd` do `$OEM$` e os comandos do arquivo de resposta continuam valendo.
- **Perfil — ajustes que só o `autounattend.xml` fazia:** o perfil e o `apply` ganham arquivos protegidos do sistema, **Finalizar tarefa**, aplicativos fixados no Iniciar, pastas do Iniciar, ícones da Área de Trabalho, efeitos visuais, resultados do Bing, Num/Caps/Scroll Lock, teclas de aderência e isolamento de núcleo.
- **Perfil — novos usuários:** a caixa **Aplicar também a novos usuários** (CLI: `apply --new-users`), desmarcada por padrão, leva os ajustes de usuário ao perfil Default, para as contas criadas depois.
- **Perfil v3:** `system.tweaks`, `system.removedApps` e `appearance.lockScreen` (imagem e dicas), com seleção na interface. A execução aplica cada item no computador (um por linha no resultado); o que o Windows instalado ou a edição não permitem sai com aviso, e a imagem da tela de bloqueio só vale em Enterprise, Education e Server.
- **App — janela de andamento:** `collection apply` (no primeiro logon e na retomada) mostra uma janela com o resultado de cada item e o resumo. Fechá-la não cancela nada; com `--silent`, `--json` ou sem sessão interativa ela não abre.
- **App — exportar pasta `WinProvision\App\`:** adicionado `AppFolderExporter` (`Extensions.OfflinePackage`), comando `winprovision collection export <saida> --collection <arq> --msi <arq.msi> [--office <office.xml>] [--offline] [--json]` e exportação pela página **App** da GUI (montando `WinProvision\App\` com MSI, `collection.ubundle` ou `collection.zip` e `office.xml` opcional; itens que ficam fora do ZIP offline são avisados).
- **App — `winprovision collection apply <pasta>`:** aplica `collection.zip` (offline) ou `collection.ubundle` (online) e `office.xml` opcional, prepara gerenciadores faltantes, pula pacotes já instalados, segue após falha, grava `result.json` (`schemaVersion: 1`, `installed`/`skipped`/`failed`), preserva a delegação sem elevação de itens por usuário (`FirstLogonTask`), instalando antes, com elevação, as dependências de máquina deles e agenda retomada automática quando há falhas.
- **Contratos de mídia e resultado de coleções (`WinProvision.Contracts`):** adicionados os caminhos canônicos da mídia (`WinProvision\WinPE\`, `WinProvision\Unattend\`, `WinProvision\App\`) e do Windows instalado em `ProvisioningMediaLayout`, além do modelo de `result.json` (`schemaVersion: 1`) em `AppCollectionResult`.
- **Layout de mídia separado por módulo:** a mídia WinPE grava `winpe-config.json` e `winpe-manifest.json` em `WinProvision\WinPE\`, `autounattend.xml` em `WinProvision\Unattend\` e os arquivos do app em `WinProvision\App\` (incluídos no manifesto SHA-256). Na pós-aplicação, apenas `WinProvision\App\` é copiada para o Windows instalado (`WinProvision\WinPE\` nunca vai para o disco). A interface do WinPE usa `WinProvision\Unattend\autounattend.xml` como padrão.
- **Página WinPE:** mostra o estado do Windows ADK, do complemento WinPE e do `oscdimg`, instala ou repara o que faltar e gera a mídia de instalação em pendrive, ISO ou pasta.
- **Instalação do Windows 11 pelo WinPE:** modo autônomo (sem intervenção, com contagem cancelável antes de apagar) ou interativo (sistema, disco, extras e revisão no próprio WinPE), com imagem oficial baixada na hora (24H2, 25H2 ou 26H2) ou arquivo local, backup FFU opcional, drivers, `$OEM$` e arquivo de resposta. Somente UEFI/GPT. Detalhes em [docs/uso/provisionamento/instalacao-automatizada-windows.md](docs/uso/provisionamento/instalacao-automatizada-windows.md#mídia-winpe-própria).
- **Formatação no WinPE tolerante a falhas passageiras:** espera os volumes montarem, repete a limpeza do disco depois de conferir a identidade, retoma a instalação interrompida logo após apagar o disco e recusa, antes de apagar, um disco em que o layout novo não caberia. Falha ao criar a Recovery depois de aplicar o Windows vira aviso.

## [2.0.0] — 2026-12-25

Primeira versão estável do **WinProvision Store** para Windows 10 (1809+) e Windows 11 (`x64`), licenciada sob **MIT**.

### Adicionado

- **Interface gráfica em Avalonia 12:** telas para descoberta, atualizações, pacotes instalados, coleções (`.ubundle` e JSON do `winget`), gerenciadores, integridade dos gerenciadores, histórico/logs, provisionamento, Microsoft Office, rede LAN, conta GitHub, extensões e configurações, com temas claro/escuro e localização `pt-BR` e `en`.
- **Arquitetura modular compatível com NativeAOT:** bibliotecas isoladas por camada (`Contracts`, `Core`, `Engine.Base`, `Orchestration`, `Composition`, `Providers`, `Platform`, `Extensions`, `Cli` e `Gui`), serialização JSON via source generators (`JsonSerializerContext`), streaming de processos e testes de fronteira em `WinProvision.Architecture.Tests`.
- **Provedores de pacotes e catálogo próprio:** suporte a **WinGet**, **Microsoft Store**, **Chocolatey**, **PowerShell 5.1**, **PowerShell 7**, **Installer Packages** e **Catálogo WinProvision** (`https://cdn.winprovisionstore.com.br/v3/winget/`), além da reconciliação local de aplicativos Windows (ARP/MSIX).
- **Installer Packages e modo offline:** gerenciador para instaladores `.exe` e `.msi` próprios publicados em pasta local/rede ou servidor HTTPS, com verificação de assinatura digital (exceção opcional por fonte), geração de índice via `winprovision pkg-index <pasta>` e pacotes ZIP offline (`winprovision offline export|install`). Detalhes em [docs/uso/pacotes/gerenciadores-e-fontes.md](docs/uso/pacotes/gerenciadores-e-fontes.md) e [docs/uso/pacotes/pacotes-offline.md](docs/uso/pacotes/pacotes-offline.md).
- **API COM do WinGet:** no modo padrão, listagem de instalados, atualizações e operações usam a API COM com fallback automático para o WinGet CLI em caso de falha; pacotes que exigem administrador são instalados por processo elevado via `WinProvision Elevator`. Pode ser desativada em Gerenciadores → WinGet.
- **Opções avançadas do WinGet:** suporte a "forçar a pasta de instalação nas atualizações", "baixar o manifesto completo junto com o instalador" e limite de tentativas antes de suprimir atualizações persistentes; pacotes portáteis sempre atualizam na pasta original.
- **Links de pacotes (`winprovision://`):** a ação "Copiar link" gera `winprovision://package?...`, abrindo os detalhes do pacote diretamente no aplicativo sem iniciar instalação. O protocolo é registrado pelo instalador MSI.
- **API local em segundo plano:** opção desligada por padrão em Configurações → Experimentais; `winprovision app status|updates|show` consulta o aplicativo aberto por canal local restrito ao mesmo usuário, sem abrir porta de rede.
- **Detecção e remoção de sobras:** após desinstalar pelas páginas Instalados, Atualizações ou Histórico, o aplicativo lista pastas, atalhos, serviços e tarefas remanescentes e remove apenas os itens marcados. Com reinício pendente, a lista aparece depois de reiniciar; se o aplicativo fechar antes, a limpeza continua na próxima abertura (`uninstall --leftovers list|remove` na CLI, com código de saída `1` quando uma sobra não pôde ser removida).
- **Desinstalação ampliada:** reconhecimento de NSIS, InstallShield, Wise e Squirrel, fallback para o desinstalador registrado quando o do WinGet falha e confirmação de remoção no registro antes de reportar sucesso.
- **Saída da CLI:** detecção de capacidades do terminal (cores ANSI no Windows 10 1809+, `NO_COLOR`, fallback ASCII e redirecionamento separado de `stdout`/`stderr`), progresso síncrono e thread-safe no `stderr` (barra com porcentagem/bytes ou indicador por etapa), erros em linguagem simples com motivo e ação sugerida, linhas fixas por pacote concluído, resumos sem `Exit code` e ajuda curta com detalhes por comando em `winprovision <comando> --help`. A saída `--json` permanece inalterada. `upgrade --all --source` também retém as atualizações persistentes suprimidas.
- **Códigos de saída e diagnóstico:** tratamento específico para cancelamento, versão já instalada, instalador que recusa administrador e falhas conhecidas na CLI do WinGet, na API COM e no desinstalador local.
- **Menos pedidos do UAC:** um único pedido de elevação vale para operações sequenciais (expira após 5 minutos ocioso), e instaladores que exigem administrador segundo o manifesto do WinGet já iniciam pelo `WinProvision Elevator`.
- **Provisionamento unificado em 7 etapas:** perfil declarativo e geração de `autounattend.xml` com suporte a WinPE, limpeza de pacotes Appx, ajustes de sistema (`Machine`/`User`), `SetupComplete` e `FirstLogon`.
- **Microsoft Office via ODT:** instalação configurável, download offline, exportação de `configuration.xml`, detecção de produtos instalados e remoção completa com o Office Deployment Tool oficial.
- **Distribuição LAN P2P (LocalSend v2):** descoberta multicast e transferência local de pacotes e instaladores (desativada por padrão e restrita à rede local).
- **Conta GitHub e sincronização opcional:** autenticação via GitHub OAuth Device Flow com tokens protegidos por Windows DPAPI, backup local e em até 3 Gists secretos (`Platform.CloudBackup`) e sincronização opcional em repositório privado `winprovision-data` (`Platform.CloudSync`).
- **Extensões integradas:** **Drivers**, **Windows Update**, **Repositórios Git** (`Extensions.GitRepositories`) e **Agent Skills** (`Extensions.AgentSkills`).
- **Plataforma e segurança:** elevação centralizada via `WinProvision Elevator` (`IElevationService`), verificação obrigatória de SHA-256 para ferramentas em `Tools/` (`ToolPins.cs` + `tool.json`), self-update MSI com SHA-256 obrigatório, redação automática de segredos em logs (`LogSanitizer`), agendador de tarefas, notificações nativas e modo de eficiência em segundo plano.
- **Instalador com interface própria:** `WinProvision.Store-<versão>-x64-Setup.exe` (WiX Burn e Avalonia, em `pt-BR` e `en`) instala, atualiza, repara e desinstala o mesmo MSI, sem criar uma segunda entrada em "Aplicativos instalados".
- **Instalador WiX MSI e CLI no `PATH`:** empacotamento WiX Toolset 5 (`installer/build-msi.ps1`) com a CLI `winprovision` registrada no `PATH` do sistema e governança completa do repositório (`SECURITY.md`, `PRIVACY.md`, `CODE_OF_CONDUCT.md`, `CONTRIBUTING.md`, `.github/CODEOWNERS`, `.github/dependabot.yml`, template de PR e formulários de issue).

### Corrigido

- **`show` na CLI:** passa a mostrar editor, licença, site e descrição quando o gerenciador os informa.
- **CLI em português:** estados, diagnósticos e a saída de `unattend` deixam de aparecer em inglês. A saída `--json` não muda.
- **Mensagens de erro da CLI:** títulos e conselhos passam a condizer com o problema (aplicativo fechado, perfil ou arquivo de resposta com erro, servidor indisponível, valor inválido), a dica de ajuda não se repete e `error` aceita decimal negativo.
- **`updates --include-unknown`:** a CLI passa a aceitar a opção, para listar o que `upgrade --all --include-unknown` atualizaria.
- **Consulta que falha na CLI:** `list` e `updates` não afirmam mais que não há pacotes ou atualizações quando um gerenciador não respondeu.
- **Fonte e escopo padrão na CLI:** `install` e `upgrade` passam a respeitar `packages.defaultSource`, e `install` respeita `packages.defaultScope`.
- **Busca do WinGet:** quando todos os nomes ou versões eram curtos, as colunas saíam trocadas e o ID do pacote vinha errado.
- **Desinstalação que exige administrador:** programas instalados só para o usuário agora pedem a permissão pelo `WinProvision Elevator`, em vez de falhar ou abrir um UAC próprio, e a recusa aparece como falta de permissão.
- **Remoção de sobras:** programas registrados com a versão no nome agora têm as sobras detectadas, itens presos são tentados de novo, serviços são parados antes de apagar, itens já removidos não geram erro e a falha mostra a causa, o arquivo preso e o programa que o usa.
- **Instalação do Chocolatey e do PowerShell 7:** sem privilégios de administrador, o reparo agora pede a confirmação do UAC em vez de falhar; e o estado dos gerenciadores PowerShell informa o que falta em vez de um código interno.
- **Fechamento inesperado como administrador:** o aplicativo mantém os objetos da API COM do WinGet vivos até o fim de cada chamada; antes, a coleta de memória podia liberá-los durante a consulta e derrubar o processo.
- **Provisionamento após formatação:** o `autounattend.xml` e a ISO embutem o perfil em vez de apontar para pastas da máquina de origem; exportar o XML não afeta a preparação do pendrive; e há aviso quando falta o instalador do WinProvision na mídia.
- **Execução de provisionamento:** suporte a cancelamento de perfil em andamento; programas já instalados são pulados sem reinstalação; e falhas temporárias de rede não ficam em cache até reiniciar o aplicativo.
- **Instalação do Windows e persistência:** idioma, contas, disco e demais opções ficam salvos e cifrados para o usuário; o nome do computador definido em Instalação vale também para o perfil; ao preparar o pendrive, o app solicita o instalador ausente; e, sem internet no primeiro logon, os programas são instalados quando a rede conectar.
- **Perfis e interface de provisionamento:** botão de exclusão envia arquivos para a Lixeira; "Ver histórico" abre diretamente a aba Provisionamento com as execuções recentes; suporte a pacotes do Chocolatey; falha no Office é exibida como aviso em vez de sucesso; o nome do computador não vaza entre perfis; o `configuration.xml` do Office acompanha exportação/importação; e dados inválidos são sinalizados antes de preparar o pendrive.
- **Uso de memória:** a memória ociosa após navegar ou rolar listas é liberada entre 10 e 20 segundos após a última interação; listas de pacotes não materializam células para colunas ocultas.
- **Colunas das listas:** "Host do instalador", "Tamanho do download" e "Data de lançamento" aparecem ao serem habilitadas, persistem entre sessões e são preenchidas sob demanda durante a rolagem.
- **Chocolatey:** o preparo do gerenciador faz apenas uma requisição ao repositório (evitando bloqueio HTTP 429) e informa claramente quando ocorre limitação de taxa.
- **`winprovision show` na Microsoft Store:** com `--source msstore`, resolve o aplicativo pelo ID do produto.
- **Seleção e contador nas listas:** "Selecionar tudo" limpa a marcação quando os itens deixam a lista, itens carregados depois não entram pré-selecionados e o contador atualiza imediatamente.
- **Escopo de reinstalação e desinstalação:** reinstalar um aplicativo de usuário mantém seu escopo sem pedir administrador; o escopo padrão de instalação não força elevação ao desinstalar aplicativos do usuário; e recusar o UAC não reabre o prompt em seguida.
- **Desinstalar de novo:** remover um programa que já saiu do computador termina com sucesso quando o ID é conhecido; um ID inexistente continua sendo erro. Uma falha informada pelo desinstalador é conferida com o estado real do Windows, e o instalador ocupado (1618) tem mensagem própria.
- **Fila e paralelismo:** selecionar vários pacotes para instalar, atualizar, desinstalar ou baixar envia todos para a fila de uma vez respeitando o limite paralelo, com cancelamento e reordenação antes do início.
- **Cancelamentos:** cancelar uma operação não dispara alerta de falha; se o programa já havia sido removido para reinstalação, o aplicativo informa que ele não está mais instalado. Ao cancelar uma desinstalação, a mensagem diz se o desinstalador parou, se ainda pode estar em execução ou se o programa já tinha saído.
- **Desempenho de busca e atualizações:** a busca no WinGet consulta o CLI com fallback para COM (retornando em cerca de 1 segundo mesmo com muitos resultados); a busca em Descobrir consulta todos os gerenciadores em paralelo; detalhes e datas de lançamento são reaproveitados entre verificações de atualização.
- **API COM do WinGet travada:** consultas que não respondem fazem fallback para o WinGet CLI em 30 segundos.
- **Detalhes e listagem do WinGet:** detalhes funcionam independentemente do idioma do Windows/WinGet, e a listagem do CLI preserva pacotes cujos textos ocupam toda a largura das colunas.
- **Atualização automática da página Instalados:** recarrega automaticamente após instalar, atualizar ou remover pacotes em outras páginas.
- **Desinstalar e reinstalar ao atualizar no Chocolatey:** a atualização parava antes de começar; agora a lista de versões confirma que o pacote pode ser instalado de novo.
- **Microsoft Store ausente:** instalar ou atualizar passa a restaurar o `store.exe` antes, como o Chocolatey e o PowerShell já faziam com o próprio motor.
- **Versão ao atualizar módulos PowerShell:** a atualização passa a respeitar a versão pedida, em vez de ir sempre para a mais recente.
- **Reinstalar pacotes existentes:** volta a reinstalar corretamente pacotes já presentes no WinGet, Chocolatey e Microsoft Store.
- **Ícones de pacotes:** compartilhamento seguro evita erro de escrita concorrente e exibe ícones corretamente também ao abrir detalhes por link.
- **Datas localizadas:** listas de pacotes, repositórios Git e backups no Gist seguem o idioma configurado no aplicativo.
- **Acessibilidade:** itens do menu lateral são anunciados pelo nome da página para leitores de tela.
