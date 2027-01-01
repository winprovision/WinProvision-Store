# Perfis declarativos (`Provisioning.Profile`)

Este guia documenta os detalhes técnicos do perfil declarativo v3 (`schemaVersion: 3`) e das garantias de segurança e idempotência na execução.

Para o guia de uso pela interface e CLI, consulte [Perfis de provisionamento](../../uso/provisionamento/perfis-de-provisionamento.md).

## Perfil declarativo v3 (`schemaVersion: 3`)

O perfil declarativo é um arquivo JSON puro (`profile.json`) com três seções de topo, só de ajustes do Windows:

- **`metadata`**: identificação e metadados descritivos do perfil.
- **`appearance`**: tema (`SystemDefault`, `Light`, `Dark`), papel de parede (`None`, `Single`, `Slideshow`, modo de ajuste e bloqueio reversível via `NoChangingWallPaper` em `HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\ActiveDesktop`) e barra de tarefas (alinhamento `Left`/`Center`, caixa de pesquisa `Hidden`/`Icon`/`Box`/`IconAndLabel` e demais ajustes visuais) `lockScreen` (`image`, com a mesma referência e validação das imagens do papel de parede, e `disableTips`), `startMenu` (`removePins`, `folders`), `desktopIcons` (ids visíveis; lista vazia oculta todos) e `visualEffects` (`mode`: `BestAppearance`, `BestPerformance` ou `Custom` com `effects`). A barra de tarefas aceita também `showEndTask`.
- **`system`**: opções do Explorador de Arquivos (`HideFileExt`, `Hidden`, `ShowSuperHidden` por `showProtectedFiles`, `LaunchTo`), `powerPlan` (`Balanced`, `HighPerformance`, `PowerSaver`), `dns` (`Automatic`, `Cloudflare`, `Google`, `Quad9`, `Custom`), `longPaths`, `powerShellExecutionPolicy` (`RemoteSigned`, escopo do usuário atual), `terminal`, `environmentVariables` (`User`/`Machine`), `fileAssociations`, `networkDrives`, `computerName`, `powerTimeouts`, `clock`, `oem`, `keyboard` (`numLock`, `capsLock`, `scrollLock`: `On`, `Off` ou `Disabled`; `stickyKeys` com `mode` `Disabled` ou `Custom` e `flags`), `disableBingResults`, `disableCoreIsolation`, `tweaks` e `removedApps`. Os dois últimos são listas de ids do catálogo `WindowsCatalogs` (`WinProvision.Contracts`); id desconhecido ou repetido é erro, e `EnableLongPaths` e `AllowPowerShellScripts` não são aceitos em `tweaks` (use `longPaths` e `powerShellExecutionPolicy`).

### Ajustes do catálogo, aplicativos e tela de bloqueio

`WindowsChanges` descreve cada id como um `WindowsChange`: ações de registro e trechos de PowerShell com escopo `Machine`, `CurrentUser` e `DefaultUser`. O `WindowsChangesApplier` aplica as de máquina num PowerShell elevado (`IElevationService`) e as do usuário atual sem elevação; chave de política do usuário que recusa a escrita é gravada com elevação em `HKEY_USERS\<SID>`. As ações `DefaultUser` e `NewUserLogon` só valem com novos usuários (abaixo). Os scripts de usuário usam `$userRoot` como raiz do registro. Valores de registro já iguais não são regravados. Depois de uma recusa de elevação, o `ElevationGate` faz os itens seguintes da mesma execução falharem sem novo pedido. Cada item é uma etapa (`tweak:<id>`, `app:<id>`, `lockScreenTips`, `lockScreenImage`).

Os ajustes de aparência, teclado, pesquisa e isolamento de núcleo são descritos por `ProfileChanges`, no mesmo formato, e viram as etapas `startPins`, `startFolders`, `desktopIcons`, `visualEffects`, `bingResults`, `lockKeys`, `stickyKeys` e `coreIsolation`. Os catálogos de ícones, pastas, efeitos e teclas de aderência ficam em `WindowsCatalogs`; os itens exclusivos do Windows 11 (`DisableSmartAppControl`, `Gallery`, `Home`, `Recall`, `DevHome`, `GameAssist`, além de `StartPins`, `StartFolders`, `Taskbar.Alignment`, `Taskbar.ShowEndTask`, `Taskbar.ShowWidgets` e `Taskbar.Search = IconAndLabel`) são centralizados em `WindowsCompatibility` e retornam aviso `PartialSuccess` em compilações anteriores a 22000. Um `Scancode Map` gerado pelo WinProvision é trocado; outro é mantido, com aviso.

A imagem usa a política `LockScreenImage` (`HKLM\SOFTWARE\Policies\Microsoft\Windows\Personalization`, do `ControlPanelDisplay.admx`), que a Microsoft [limita a Enterprise, Education e Server](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-admx-controlpaneldisplay); o [Personalization CSP](https://learn.microsoft.com/windows/client-management/mdm/personalization-csp) tem limite equivalente e é uma interface de MDM, por isso não é usado. Nas demais edições, a etapa sai com aviso. A imagem é copiada para `%ProgramData%\WinProvision\LockScreen`.

### Novos usuários (perfil Default)

`ProvisioningRunner.RunAsync(..., applyToNewUsers: true)` acrescenta as etapas `newUsers:*`. O `NewUsersPlan` separa o que o perfil grava por usuário, e o `NewUsersApplier` roda **um** PowerShell elevado que faz `reg load HKU\WinProvisionDefault` do `NTUSER.DAT` do perfil Default (caminho de `ProfileList\Default`), grava item a item e faz `reg unload` num `finally`, com novas tentativas; se o hive continuar carregado, sai a etapa `newUsers:unload` como falha. Iniciado o processo, o cancelamento não o interrompe. O script vai num arquivo temporário (não caberia na linha de comando), e o processo elevado só o executa se o SHA-256 conferir.

O que o Windows sobrescreve ao montar a conta vai para `%ProgramFiles%\WinProvision\NewUsers\UserOnce.ps1` (pasta que só administradores alteram; o papel de parede é copiado para `Wallpapers` ao lado), chamado pelo valor `RunOnce\WinProvisionNewUser` gravado no perfil Default. Sem nada para o primeiro logon, o script e o `RunOnce` anteriores são removidos. O bloqueio do papel de parede só entra se a cópia da imagem e o registro do primeiro logon derem certo; a imagem é gravada a partir dos bytes cujo hash foi conferido. As unidades de rede ficam por último, com a entrada do `net use` fechada. O `dry-run` só lista as etapas.

Programas e Office não fazem parte do perfil: são da coleção de pacotes e do `office.xml` (`winprovision collection apply`). O `collection apply` também aplica o `profile.json` da pasta, antes dos programas, pelo mesmo `ProvisioningRunner`: `ProvisioningRunHooks` dá as novas tentativas, pula as etapas já concluídas na retomada e informa cada etapa ao `result.json` e à janela. `ProfileFolder` leva o perfil e as imagens dele. Cada execução do `ProvisioningRunner` abre um lote em `IElevationService.BeginBatch`: o primeiro consentimento vale para os itens de máquina seguintes e é descartado no fim (a não ser que as Configurações o guardem pela sessão). Perfis de outra `schemaVersion` são recusados, sem conversão.

### Fonte única de verdade e persistência

Na interface gráfica, o nome do computador do perfil também vai para o plano Unattend; aparência e ajustes são só do perfil. O estado local de cada perfil é persistido por usuário no computador.

### Validação estrita e execução segura

- **Esquema rígido**: o serializador utiliza `UnmappedMemberHandling = Disallow` e tamanho máximo de 1 MB. Qualquer campo desconhecido ou fora do formato esperado é recusado com a posição exata no JSON.
- **Mesclagem segura do Windows Terminal**: `TerminalSettingsApplier` atualiza apenas as propriedades declaradas no perfil (perfil padrão, esquema de cores, fonte e tamanho) em instalações estáveis, Preview ou sem pacote. Antes de gravar o `settings.json`, o arquivo original é preservado em uma cópia `.bak`.
- **Simulação (`--dry-run`)**: valida o perfil e exibe o plano de alterações sem modificar o sistema.
- **Cancelamento**: execuções em andamento podem ser canceladas de forma limpa.
- **Reexecução**: os ajustes de registro e de sistema podem ser aplicados de novo com segurança.

### Restrições de segurança do JSON

Para que perfis possam ser compartilhados e versionados sem vazamento de dados, o perfil declarativo v3 **não armazena**:

- Senhas de usuário ou de rede.
- Chaves de produto.
- Tokens de autenticação ou credenciais.
- Imagens embutidas em Base64 (wallpapers são referenciados por caminho local ou hash no cache/repositório).
- Dados específicos de hardware ou máquina.
- Scripts arbitrários embutidos.

> Campos ausentes em `system` e `appearance` não alteram a configuração atual do Windows.

## Referências

- [Unattend e mídia de instalação](unattend-e-midia.md)
- [Referência da CLI](../../uso/cli/referencia-cli.md)
- [Motores e Tools](../pacotes/motores-e-tools.md)
