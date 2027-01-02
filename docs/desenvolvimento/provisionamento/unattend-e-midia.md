# Gerador `autounattend.xml` e mídia (`Provisioning.Unattend`)

O módulo `Provisioning.Unattend` gera arquivos de resposta válidos para o Windows Setup, cobrindo os três passes oficiais em sequência: **`windowsPE` → `specialize` → `oobeSystem`**.

Para o guia de uso pela interface e pela CLI, consulte [Instalação automatizada do Windows](../../uso/provisionamento/instalacao-automatizada-windows.md).

## Presets disponíveis

| ID | Descrição |
| :--- | :--- |
| `default` | Conta local `Admin`, configurações expressas desativadas e criptografia automática do dispositivo impedida. |
| `corporate` | Expiração de senha (90 dias) e bloqueio de conta. |
| `vm` | Ignora requisitos do Windows 11 e de rede e a tela de Wi-Fi. |

## Recursos técnicos e segurança

- **Codificação de senhas (`UnattendPasswordEncoder`)**: aplica o formato oficial aceito pelo Windows Setup quando `PlainText=false`, codificando em Base64 a string UTF-16LE da senha concatenada ao sufixo do elemento (`Password` ou `AdministratorPassword`). Trata-se de ofuscação de compatibilidade do Setup, não de criptografia.
- **`LabConfig` completo**: quando a opção de ignorar requisitos do Windows 11 está ativa, o arquivo grava as cinco chaves oficiais (`BypassTPMCheck`, `BypassSecureBootCheck`, `BypassRAMCheck`, `BypassCPUCheck` e `BypassStorageCheck`) em dois comandos compactos dentro de `windowsPE` para respeitar o limite de tamanho por comando do Setup.
- **Limpeza de `Wifi.xml`**: perfis Wi-Fi embutidos temporariamente para configuração de rede são removidos após a importação para não permanecerem gravados em disco.
- **Validação anti-XXE**: o plano passa pelo `UnattendValidator` antes de gerar o XML; `unattend validate` confere a estrutura de um arquivo pronto, com `DtdProcessing = DtdProcessing.Prohibit` e limite de 5 MB. Não há importação de XML.
- **Contas locais**: a primeira conta é obrigatoriamente administradora, e há um logon automático (dela ou do `Administrator` interno).
- **Só instalação e OOBE**: o arquivo não leva ajustes do Windows, aparência nem remoção de aplicativos; isso é do [perfil](perfis-e-fases.md).
- **Criptografia do dispositivo:** `PreventDeviceEncryption` grava a chave do BitLocker no `specialize`, antes da criptografia automática.
- **Nomes 8.3 e arquivo de paginação no `specialize`:** `Disable8Dot3Names`, `PagingFile`, `PagingInitialMb` e `PagingMaximumMb` ficam em `UnattendSystemSection` e são aplicados pelo próprio XML no pass `specialize`, independentemente do modo WinPE.
- **Exportação de planos editáveis**: `winprovision unattend plan` grava um JSON editável omitindo segredos (chave de produto, senhas e XML de Wi-Fi), para que sejam adicionados apenas no momento da geração.

## Primeiro logon

O módulo grava só o arquivo de resposta e não procura nem instala o aplicativo. A pasta `WinProvision\App\` é do **App** (`winprovision collection export`), e quem cria o gatilho de primeiro logon é a mídia **WinPE** (abaixo).

## Referências

- [Perfis declarativos](perfis-e-fases.md)
- [Referência da CLI](../../uso/cli/referencia-cli.md)
- [Pacotes offline](../pacotes/pacotes-offline.md)

## Mídia WinPE própria

A mídia WinPE própria é gerada pelo módulo `Extensions.WinPe`, com `winpe-config.json` (`schemaVersion: 3`), `windows-releases.json` (snapshot da lista de versões usado pelo modo interativo sem acesso ao GitHub) e `winpe-manifest.json` em `WinProvision\WinPE\`, `autounattend.xml` em `WinProvision\Unattend\` e os arquivos do app em `WinProvision\App\`. Arquivos `winpe-config.json` de versões anteriores (ex.: `schemaVersion: 2`) não são lidos e retornam mensagem explícita de versão não suportada. Os catálogos de imagem vêm de `data/windows-releases.json` (embutido no módulo e atualizado em segundo plano por `WindowsReleaseCatalogClient` a partir da branch `main` do GitHub com ETag e cache em `%LocalAppData%\WinProvision\Cache\windows-releases.json`, com override por `WINPROVISION_WINDOWS_RELEASES_URL` e fallback silencioso para a cópia embutida em caso de 404, falha de rede ou JSON inválido). Apenas `https://` em `download.microsoft.com` ou `go.microsoft.com` é aceito; o antigo `enum WindowsRelease` foi removido. Enquanto o usuário não escolhe uma versão explicitamente (`UiLayoutStore.ProvisioningTarget.VersionPinned`), o seletor segue a versão padrão (`isDefault: true`) da família.

A origem `IncludeOfficialEsd` baixa o ESD oficial via `WindowsImageCacheService` (`%LocalAppData%\WinProvision\Cache\WindowsImages\<releaseId>\`, reaproveitando `WindowsImageCatalog` e `WindowsImageDownloader`), copia-o sempre para `sources\install.esd` fora do `boot.wim` e de `.winprovision-boot-files`, confere o hash do arquivo efetivamente gravado na mídia e grava o `winpe-config.json` final como `LocalMedia` resolvido por `EditionId` (nunca por índice fixo, já que ESDs oficiais contêm índices 1–3 de Setup/WinPE). Antes de construir o `boot.wim`, o gerador valida espaço livre e recusa unidades `FAT`/`FAT32` para arquivos ou ISOs de 4 GB ou mais (no pendrive USB a partição `WPDATA` já é NTFS). No modo interativo com imagem incluída (`RestrictToMediaImage`), a interface oculta o download online, lê os idiomas via `DISM /Get-WimInfo`, lista apenas as edições instaláveis e exibe resumo fixo quando há só uma edição e um idioma. Quando o arquivo de resposta vem do Provisionamento, ele é gerado sem o pass `windowsPE` para evitar execução dupla pelo `wpeinit`.

### WinProvision no Windows instalado

A pasta App levada na mídia (campo **Pasta App do WinProvision para o Windows novo**, `bootstrapSourceDirectory`) precisa ter o `WinProvision.Store-*.msi`; sem ele a mídia não é gerada. Com o campo vazio, a GUI monta a pasta numa pasta temporária (`ProvisioningHubViewModel`, apagada depois da geração; sobras `winpe-app-*` sem a trava `.lock` em uso são apagadas no começo da próxima) com o que está nas abas (copiado antes do primeiro download, depois do `autounattend.xml`) e, sem MSI escolhido, baixa o da release `v<versão em execução>` do repositório oficial, com o SHA-256 obrigatório; até a `2.0.0`, cujo MSI não aplica a pasta, não há download (`OfficialInstallerProvider`, cópia guardada em `%LOCALAPPDATA%\WinProvision\media-installer`). Depois de aplicar a imagem, o agente copia `WinProvision\App\` para `C:\WinProvision\App` (falha na cópia é falha da instalação), grava `Windows\Setup\Scripts\WinProvisionFirstRun.ps1` e liga três gatilhos (`WinPeFirstRunHooks`):

| Gatilho | Contexto | O que faz |
| :--- | :--- | :--- |
| `Windows\Setup\Scripts\SetupComplete.cmd` | `SYSTEM` | Só instala o MSI. |
| `FirstLogonCommands` em `Panther\unattend.xml` | Primeiro logon, elevado para administradores | Instala o MSI se faltar e agenda a aplicação (tarefa `WinProvision First Run Apply`). |
| `WinProvisionAwaitAdministrator.cmd`, na pasta Inicializar de todos os usuários | Cada logon; só age para um administrador | Instala e aplica quando o app não chegou a ser instalado (ver abaixo). |

O segundo gatilho existe porque o Windows [ignora o `SetupComplete.cmd`](https://learn.microsoft.com/windows-hardware/manufacture/desktop/add-a-custom-script-to-windows-setup) com chave OEM, exceto no Enterprise e no Server. Um `SetupComplete.cmd` do `$OEM$` é chamado depois do nosso, e os comandos do arquivo de resposta são mantidos, e o do WinProvision entra como `Order` 1 (e o de limpeza por último) nos [`FirstLogonCommands`](https://learn.microsoft.com/windows-hardware/customize/desktop/unattend/microsoft-windows-shell-setup-firstlogoncommands). Sem arquivo de resposta, é criado um só com esse comando, para o OOBE continuar perguntando tudo. O trecho `# WinProvision zero-touch` de um arquivo de resposta gerado por versões anteriores é retirado, para haver um disparo só.

O Windows só mostra a área de trabalho depois que os [`FirstLogonCommands`](https://learn.microsoft.com/windows-hardware/customize/desktop/unattend/microsoft-windows-shell-setup-firstlogoncommands) terminam, e um processo separado continua sem eles. Por isso o comando do WinProvision não aplica a pasta: registra a tarefa `WinProvision First Run Apply` (o mesmo usuário, interativa, `RunLevel Highest`, também no logon), inicia-a e retorna. A tarefa (`-Phase Apply`) espera o Explorer da sessão, o fim da animação do primeiro logon e o `WinProvisionFirstRun.pending` sumir (com a área de trabalho já de pé, o arquivo é esperado por cerca de 2 minutos; sem ela, até cerca de 15 minutos; depois aplica assim mesmo), roda `collection apply C:\WinProvision\App --yes --new-users --setup-screen`, abre o aplicativo sem elevação (tarefa temporária `WinProvision Open App`) e se remove. O `.pending` é criado pelo WinPE, porque os comandos podem começar juntos, e apagado pela limpeza, que registra início e fim no log. Os avisos do primeiro logon (instalação que falha e conta comum) são mostrados por outro processo, depois que a área de trabalho aparece, sem prender o comando. Se o computador reiniciar no meio, o próximo logon continua. Ao registrar a retomada `WinProvision Collection Resume`, a CLI remove a tarefa do primeiro logon, e a retomada assume; antes disso, é a própria tarefa que recomeça, no máximo 3 vezes. Se a tarefa não começar em 2 minutos (conta comum, UAC com as credenciais de outro administrador ou Agendador indisponível), ela é encerrada e removida, e a aplicação roda dentro do próprio comando, sob a animação.

Com o perfil Default presente, o agente também o carrega (`reg load`) e grava `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\StartShownOnUpgrade = 1`, para o Iniciar do Windows 11 não abrir sozinho sobre a tela. O valor não é documentado pela Microsoft ([fonte da comunidade](https://oofhours.com/2024/04/27/new-tweak-added-to-autopilot-branding/)). Se ele já existe, nada muda; senão, o marcador `Setup\Scripts\WinProvisionFirstRun.startmenu` registra que foi a mídia que o criou. No primeiro logon, antes do MSI, o script agenda `WinProvision Restore Start Menu` (mesmo administrador, no logon; numa conta comum, um processo à parte), que espera a área de trabalho, mais 60 segundos e o fim da aplicação (o mutex do script, porque `collection apply --new-users` carrega o mesmo hive e repete o `reg load` por até 10 segundos), apaga o valor da conta e do perfil Default e se remove. Se o Default não puder ser alterado ou descarregado, a tarefa do administrador tenta no logon seguinte; o processo da conta comum não tenta de novo. A limpeza de inicialização (SYSTEM), quando ainda registrada (pelo `SetupComplete` numa conta comum, ou num logon interrompido), também o apaga do perfil Default. Sem o marcador, nada é apagado.

O `SetupComplete` e o primeiro logon criam a chave `HKLM\SYSTEM\CurrentControlSet\Control\Network\NewNetworkWindowOff`, para a pergunta **permitir que seu computador seja descoberto** não cobrir a tela. A rede fica como pública, sem descoberta, e a chave permanece no Windows instalado. A Microsoft [documenta essa chave](https://learn.microsoft.com/previous-versions/windows/it-pro/windows-server-2008-R2-and-2008/gg252535(v=ws.10)) para o Windows 7 e o Server 2008 R2.

No primeiro logon, antes da aplicação, o script tira senhas, chave e perfil Wi-Fi das cópias do arquivo de resposta em `Panther` (`unattend.xml`, `unattend-original.xml` e `Unattend\unattend.xml`), sem mexer nos comandos; um último `FirstLogonCommands` apaga os arquivos. O Windows não garante que os comandos seguintes sejam lidos se o arquivo sumir antes. A limpeza inclui também `System32\Sysprep\unattend.xml`, `C:\unattend.xml` e `C:\autounattend.xml`. Para o logon interrompido ou sem elevação, o `SetupComplete`, o primeiro logon e o `collection apply` de uma conta comum registram a tarefa `WinProvision Answer File Cleanup` (SYSTEM, na inicialização): ela tira as senhas e apaga os arquivos, removendo-se, só quando a fase de primeiro logon terminou antes do boot atual (marcador `first-logon.done`) ou quando algum perfil é anterior ao boot atual.

Numa conta que não é administradora, o `collection apply` não instala nada: pede o UAC uma vez para registrar a retomada no logon de qualquer administrador, e o script mostra na tela se ela foi mesmo registrada. Sem o app instalado (chave OEM, em que o `SetupComplete` não roda), a conta comum não tenta instalar e vê que é preciso um administrador. O log é `ProgramData\WinProvision\Logs\first-run.log`; a conta que não pode gravar nele usa `%LOCALAPPDATA%\WinProvision\Logs\first-run.log`.

A pasta `C:\WinProvision` recebe, no WinPE, permissão de escrita só para Administradores e SYSTEM. Com pasta `App`, um arquivo de resposta importado é recusado quando a primeira conta local ou a do logon automático não é administradora.

O terceiro gatilho é `WinProvisionAwaitAdministrator.cmd`, na pasta [Inicializar](https://learn.microsoft.com/windows/win32/shell/knownfolderid#FOLDERID_CommonStartup) de todos os usuários (`ProgramData\Microsoft\Windows\Start Menu\Programs\StartUp`), onde só administradores escrevem. Ele roda a cada logon, sem processo residente: numa conta comum, com o app instalado ou num logon em que o `FirstLogon` já rodou não faz nada; para um administrador sem o app, e sem o primeiro logon em andamento, avisa, pede o UAC e roda a fase `FirstLogon` elevada. O arquivo é apagado assim que o MSI é instalado, por qualquer das fases ou pelo próprio MSI numa instalação manual, e também sem MSI na pasta ou na terceira instalação que falhar (UAC recusado não conta).

A mídia já cria, vazios, os arquivos que o processo elevado grava em `ProgramData\WinProvision` (registros e pastas `App`, `LockScreen` e `Logs`): eles são dos administradores, e uma conta comum não os substitui nem troca uma pasta por uma junção.

O script chama `collection apply --setup-screen`: a CLI abre `WinProvision.Gui.exe --setup-screen <pipe>` e publica o andamento no mesmo canal da janela pequena (`CollectionProgressChannel`), com os tipos `plan`, `progress`, `retry`, `online` e `administrator` a mais. A tela (`Features/Setup` na GUI) só mostra: não monta os serviços do aplicativo, não fica residente depois de fechada e uma tela nova (retomada) fecha a anterior. Numa conta comum, se o aviso não chegar à tela (a CLI espera até 2 minutos), o script o mostra em uma caixa de mensagem. "Reiniciar agora" e "Sair da conta" esperam o script do primeiro logon (ou a tarefa que aplica) e os demais `FirstLogonCommands`, até a limpeza (`Setup\Scripts\WinProvisionFirstRun.pending`), por até 5 minutos.

Um arquivo de trava impede duas instalações do MSI ao mesmo tempo. Se a instalação falhar no primeiro logon, uma mensagem aparece na tela; os registros ficam em `C:\ProgramData\WinProvision\Logs\first-run.log` e `first-run-msi-*.log`.

### Geração da mídia

O `boot.wim` já com componentes e idioma fica em cache (chave `v3`) quando não há drivers injetados. A chave inclui o SHA-256 do `winpe.wim` do ADK e se o pacote `pt-BR` está mesmo disponível, então reparar ou atualizar o ADK gera outro modelo. O arquivo só recebe o nome definitivo depois de copiado por inteiro; um modelo que não monta é descartado e refeito a partir do `winpe.wim`. Falha ao gravar o cache vira aviso.

`/Set-AllIntl` só é usado com `en-US` ou com `pt-BR` instalado na imagem; para outros idiomas mudam apenas os formatos regionais e o teclado. Uma montagem deixada por uma geração interrompida é descartada e, se estiver inacessível, remontada antes de nova tentativa.

Um driver recusado pelo DISM, ou uma pasta de drivers sem `.inf`, vira aviso no resultado e a mídia é gerada assim mesmo. Se o DISM esgotar o tempo nessa etapa, a geração falha, porque a imagem pode ter ficado pela metade.

A imagem local vai para `sources` com o nome de `image.local.fileName` ou, sem ele, como `install` mais a extensão da origem. As partes de um `.swm` são renomeadas em sequência (`install.swm`, `install2.swm`...). São recusados, antes de construir o `boot.wim`, o nome `boot.wim`, uma extensão diferente da origem e `expectedSha256` com `.swm`. O `expectedSha256` de `.wim` e `.esd` é conferido antes da cópia.

Só uma geração roda por vez: a pasta protegida `%ProgramData%\WinProvision-WinPeWork` fica reservada por um arquivo aberto, que o Windows solta mesmo se o processo cair. Sem isso, a limpeza de sobras apagaria a pasta de outra geração. Se a mídia ficou pronta e só a limpeza falhou, o resultado é sucesso com aviso.

### Modo interativo e perfil da interface

Na aba **Gerar mídia** do app, o modo é a primeira escolha. No interativo, origem, versão, idioma, edição e escopo de limpeza são só valores iniciais, e as opções que o WinPE ignora (política e desempate de disco, mídia desconhecida, disco vazio, contagem e pausa antes de apagar) ficam ocultas e são gravadas com o padrão.

No modo interativo a pessoa escolhe no WinPE o sistema (baixar ou imagem local, versão, idioma e edição), o disco, o que apagar e os extras, pode voltar um passo por vez e atualizar os discos até a revisão e só apaga depois de digitar `APAGAR`. As travas de reinstalação e de disco vazio valem para o modo autônomo; no interativo, a instalação anterior pela mesma mídia vira aviso no disco. Depois de uma falha, a interface permite tentar de novo: os discos são sondados outra vez, uma `WP_STAGE` válida é retomada e um backup FFU já feito não se repete.

Versão, idioma e edição do download vêm do catálogo oficial; a imagem local mostra as edições que ela contém. A rede só é testada quando o catálogo é consultado, então a imagem local continua disponível sem internet. Na tela de extras aparece só o que a mídia tem (backup FFU, arquivo de resposta, `$OEM$` e drivers para o Windows instalado), além da ação ao terminar. No assistente de terminal (`winpe-agent` sem a interface), só a edição do download é perguntada e os extras ficam como a mídia os definiu.

No modo interativo, a primeira tela abre enquanto os drivers da mídia carregam; o topo mostra o estado deles e o da rede. A sondagem dos discos e o que usa a rede esperam os drivers terminarem. A rede só é testada de antemão quando a mídia está configurada para baixar a imagem.

O andamento segue a ordem do plano. Enquanto as partições são alteradas, a instalação não pode ser cancelada. Numa falha, a tela mostra o motivo e o que aconteceu com o disco, guarda a mensagem completa em "Detalhes técnicos" e copia os registros para o volume escolhido, em `WinProvision\Logs`.

Depois de cada alteração no disco, o motor relê os discos até confirmar as partições e as letras esperadas, inclusive a partição EFI, por até 10 tentativas com intervalo de 1 segundo, porque o Windows monta os volumes de forma assíncrona. O bloqueio dos volumes antigos antes da exclusão seletiva também é repetido, 10 vezes a cada 500 ms. A criação do pendrive usa a mesma espera.

Quando o `diskpart` falha em um script que começa em `CLEAN` (disco do Windows ou de dados), o motor confere de novo o número de série, o modelo e o tamanho do disco e repete o script, até 3 tentativas no total. Tempo esgotado e scripts que encolhem ou preservam partições não são repetidos.

Quando a mídia inicia de novo e encontra uma `WP_STAGE` íntegra, a instalação continua a partir dela, sem baixar a imagem outra vez. Isso vale também quando a energia caiu depois de apagar as partições antigas e antes de criar as novas, caso em que só a `WP_STAGE` resta no disco. A imagem e o `stage-state.json` são descarregados do cache para o disco antes de apagar qualquer partição. Uma `WP_STAGE` que não pode ser aproveitada gera um aviso com o motivo.

O espaço antes da `WP_STAGE` precisa comportar EFI, MSR e 20 GiB para o Windows. O planejador descarta partições que não atendem e o motor confere a posição real antes de apagar qualquer partição. Em discos com setor nativo de 4 KB, a partição EFI tem no mínimo 300 MB: um valor menor é elevado e a revisão mostra um aviso.

Se a remoção da `WP_STAGE`, a extensão do volume ou a criação da Recovery falhar depois de o Windows ter sido aplicado, e o volume do Windows continuar presente, a instalação prossegue até a inicialização e termina com um aviso. Nesse caso o `winre.wim` fica em `Windows\System32\Recovery`.

A interface gráfica (`winpe-ui`) lê o arquivo opcional `WinProvision\WinPE\pe-ui-profile.json` da mídia. Ele muda só o que aparece: nomes das etapas, edições oferecidas (entre as que o catálogo ou a imagem têm) e campos da revisão. O que faltar usa o padrão; um arquivo inválido ou com campo desconhecido é ignorado com aviso. `OsDisk` e `WipedDisks` precisam aparecer sempre.

```json
{
  "schemaVersion": 1,
  "steps": { "system": "Windows" },
  "editions": [ { "id": "Professional", "label": "Pro" } ],
  "reviewRight": [ { "field": "FfuBackup", "when": "FfuEnabled" }, { "field": "FinalAction" } ]
}
```

Campos: `System`, `Language`, `OsDisk`, `WipedDisks`, `KeptDisks`, `AnswerFile`, `Oem`, `Drivers`, `FfuBackup` e `FinalAction`, em `reviewLeft` ou `reviewRight`. Condições (`when`): `Always`, `FfuEnabled`, `OemEnabled`, `DriversPresent` e `DownloadImage`.
