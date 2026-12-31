# Histórico de alterações

Todas as mudanças relevantes do **WinProvision Store** são documentadas neste arquivo.

O formato segue [Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/) e o versionamento segue [Semantic Versioning](https://semver.org/lang/pt-BR/).

## [Não lançado]

### Adicionado

- **Mídia WinPE própria:** a aba **Gerar mídia** mostra o estado do Windows ADK, do complemento WinPE e do `oscdimg`, instala ou repara o que faltar e gera a mídia em pendrive, ISO ou pasta. A instalação do Windows 11 (somente UEFI/GPT) roda em modo autônomo, com contagem cancelável antes de apagar, ou interativo, com imagem oficial baixada na hora (24H2, 25H2 ou 26H2) ou arquivo local, backup FFU opcional, drivers, `$OEM$` e arquivo de resposta. A formatação espera os volumes montarem, repete a limpeza do disco depois de conferir a identidade, retoma a instalação interrompida logo após apagar o disco e recusa, antes de apagar, um disco em que o layout não caberia. Detalhes em [docs/uso/provisionamento/instalacao-automatizada-windows.md](docs/uso/provisionamento/instalacao-automatizada-windows.md#mídia-winpe-própria).
- **WinProvision no Windows novo:** com a pasta `WinProvision\App\` na mídia, o Windows instalado recebe o WinProvision no primeiro logon, aplica a pasta depois que a área de trabalho aparece (também para contas criadas depois) e abre o aplicativo, sem a pergunta de descoberta na rede (que fica como pública), também sem arquivo de resposta e com chave OEM. A mídia só é gerada se a pasta tiver o MSI. Só Administradores e SYSTEM escrevem em `C:\WinProvision`, e um arquivo de resposta cuja primeira conta (ou a do logon automático) não seja administradora é recusado. Se o aplicativo não chegar a ser instalado (chave OEM com primeira conta comum), o logon de um administrador avisa, pede o UAC, instala e aplica a pasta.
- **Tela do primeiro logon:** a pasta é aplicada numa tela cheia, **Preparando seu computador**, com etapas, andamento por item, espera da internet, resumo com falhas e **Tentar de novo**, reinício só pelo botão e aviso para conta não administradora. A retomada usa a mesma tela. Ela busca o primeiro plano no começo, para a barra de tarefas e o menu Iniciar não a cobrirem. A mídia também impede o Iniciar de abrir sozinho no primeiro logon, com um valor de registro que sai depois que a área de trabalho aparece.
- **`winprovision collection apply <pasta>` e `collection export`:** montam e aplicam a pasta `WinProvision\App\` (MSI, perfil com as imagens, coleção online ou `collection.zip` offline e `office.xml`). A aplicação segue a ordem Configurações, programas e Office, pula o que já está instalado, faz 2 novas tentativas por item, grava `result.json` e retoma sozinha até 3 vezes, usando uma cópia local (o pendrive já pode ter sido retirado). Só instala numa conta de administrador, na própria sessão (elevado e sem como confirmar o usuário da sessão, como na sessão 0, não instala), pede para o Windows não suspender por inatividade e, fora da tela do primeiro logon, mostra uma janela de andamento (não há janela com `--silent`, `--json` ou sem sessão interativa). Em máquina virtual, instala as ferramentas de convidado da imagem conectada como CD/DVD.
- **Perfil v3:** `system.tweaks`, `system.removedApps`, `appearance.lockScreen`, arquivos protegidos do sistema, **Finalizar tarefa**, aplicativos fixados e pastas do Iniciar, ícones da Área de Trabalho, efeitos visuais, resultados do Bing, Num/Caps/Scroll Lock, teclas de aderência e isolamento de núcleo. Cada item sai em uma linha do resultado, e o que o Windows ou a edição não permitem sai com aviso. A imagem da tela de bloqueio entra na sincronização da nuvem privada.
- **Perfil — novos usuários:** **Aplicar também a novos usuários** (CLI: `apply --new-users`), desmarcada por padrão, leva os ajustes de usuário ao perfil Default.

### Alterado

- **Provisionamento vira uma página da barra lateral** (`Ctrl+5`), no lugar da extensão que se ligava em **Mais**, com as abas **Configurações**, **Programas**, **Windows** e **Gerar mídia**. O assistente de configurações passa de 7 para 4 etapas. As exportações (`autounattend.xml`, perfil, comando FirstLogon e pasta `WinProvision\App\`) ficam em **Exportações**, na aba **Gerar mídia**.
- **Abas do Provisionamento redesenhadas:** botão principal fixo no rodapé, contagem de alterações por seção, busca em **Remover bloatware**, **Não alterar/Sim/Não** em transparência, widgets, Visão de Tarefas, segundos e ocultar a barra, nome do computador só na aba **Windows** e, em **Gerar mídia**, cartões das outras abas, seções fechadas com resumo e tamanho estimado antes de gerar.
- **Perfil só com ajustes:** programas e Microsoft Office saem do perfil; são da coleção de pacotes e do `office.xml`. `apply` aceita só `schemaVersion: 3`: perfis anteriores são recusados, sem conversão, e os três perfis embutidos saem. `samples/workstation-profile.json` passou para o formato novo. Um perfil sem elevação pede administrador uma vez para todos os itens de máquina.
- **`autounattend.xml` só com instalação e OOBE:** o arquivo não leva disco, partições, imagem, aparência, ajustes do Windows, remoção de aplicativos, programas, perfil nem Office, e não roda nada do WinProvision no primeiro logon. Com uma mídia da Microsoft, só o Windows é instalado, e o Setup pergunta o disco. **Impedir a criptografia automática do dispositivo**, nomes 8.3 e arquivo de paginação continuam no arquivo (os dois últimos no expansor **Armazenamento** da aba **Windows**). Há sempre um logon automático, e a primeira conta é obrigatoriamente administradora. As senhas são limpas das cópias em `Windows\Panther` e as cópias são apagadas depois do primeiro logon (ou na inicialização seguinte, se ele for interrompido).
- **Planos antigos do Unattend:** `unattend plan` e `generate` com `--plan` avisam quando o plano tem escolhas que saíram do produto.

### Corrigido

- **Unattend — prontidão:** um erro em script de implantação deixa de aparecer como **Pronto**.
- **Unattend — `PagingFile = None`:** o `specialize` deixa de travar no PowerShell 5.1 pedindo confirmação para substituir o valor.
- **Coleção offline — download do WinGet:** se o `winget download` sem fonte falhar (por exemplo, erro de certificado da Microsoft Store), o download é repetido só na fonte `winget`.
- **Coleções — UTF-8 com BOM:** um `.ubundle` ou JSON do WinGet salvo com BOM (padrão do PowerShell 5.1) deixa de ser recusado como "JSON inválido".
- **Microsoft Store — instalação nova:** o app espera até cerca de 10 minutos pelo `store.exe` depois do `wsreset` (sem rede, continua desistindo em 30 s) e repete a instalação quando a Store se atualiza no meio dela.

### Removido

- **Unattend:** a predefinição **Limpo / Privacidade** (`--preset clean`), **Importar XML** (`--from-xml`), a política do AppLocker, o componente XML extra, a opção de não entrar sozinho, `--ask-disk`, o script `pe.cmd` e o particionamento (agora do WinPE), **Permitir desinstalar o Microsoft Edge**, **Apagar junções antigas** e a mídia própria (pendrive zero-touch, `unattend.iso` e `winprovision unattend bundle`).
- **Perfil:** a limpeza de temporários (`system.tempCleanup`).
- **Receitas por fase:** as receitas `schemaVersion: 1`, `winprovision apply --phase` (e `--continue-on-error`), `offline install --phase setup-complete` e os módulos `SystemTweaks` e `AppxCleanup`.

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
