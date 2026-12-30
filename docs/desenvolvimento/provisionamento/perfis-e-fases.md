# Perfis declarativos (`Provisioning.Profile`)

Este guia documenta os detalhes técnicos do perfil declarativo v2 (`schemaVersion: 2`) e das garantias de segurança e idempotência na execução.

Para o guia de uso pela interface e CLI, consulte [Perfis de provisionamento](../../uso/provisionamento/perfis-de-provisionamento.md).

## Perfil declarativo v2 (`schemaVersion: 2`)

O perfil declarativo é um arquivo JSON puro (`profile.json`) estruturado em quatro seções de topo:

- **`metadata`**: identificação e metadados descritivos do perfil.
- **`appearance`**: tema (`SystemDefault`, `Light`, `Dark`), papel de parede (`None`, `Single`, `Slideshow`, modo de ajuste e bloqueio reversível via `NoChangingWallPaper` em `HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\ActiveDesktop`) e barra de tarefas (alinhamento `Left`/`Center`, caixa de pesquisa `Hidden`/`Icon`/`Box`/`IconAndLabel` e demais ajustes visuais).
- **`system`**: opções do Explorador de Arquivos (`HideFileExt`, `Hidden`, `ShowSuperHidden=0`, `LaunchTo`), `powerPlan` (`Balanced`, `HighPerformance`, `PowerSaver`), `dns` (`Automatic`, `Cloudflare`, `Google`, `Quad9`, `Custom`), `longPaths`, `powerShellExecutionPolicy` (`RemoteSigned`, escopo do usuário atual), `terminal`, `environmentVariables` (`User`/`Machine`), `fileAssociations`, `networkDrives`, `computerName`, `powerTimeouts`, `clock`, `oem` e `tempCleanup`.
- **`software`**: lista de `packages` (provedores `winget`, `choco` ou `store`, com escopo opcional `user` ou `machine`) e bloco opcional `office` (mutuamente exclusivo entre `configurationFile` com `sha256` obrigatório ou parâmetros declarativos como `productId`, `channel`, `languages`, `architecture` e `excludedApps`).

### Fonte única de verdade e persistência

Na interface gráfica, as escolhas compartilhadas entre o perfil declarativo e o plano Unattend (idioma, nome do computador, aparência, opções do Explorador, lista de programas e configuração do Office) são mantidas sincronizadas em uma única fonte de verdade durante toda a edição. O estado local de cada perfil é persistido por usuário no computador.

### Validação estrita e execução segura

- **Esquema rígido**: o serializador utiliza `UnmappedMemberHandling = Disallow` e tamanho máximo de 1 MB. Qualquer campo desconhecido ou fora do formato esperado é recusado com a posição exata no JSON.
- **Mesclagem segura do Windows Terminal**: `TerminalSettingsApplier` atualiza apenas as propriedades declaradas no perfil (perfil padrão, esquema de cores, fonte e tamanho) em instalações estáveis, Preview ou sem pacote. Antes de gravar o `settings.json`, o arquivo original é preservado em uma cópia `.bak`.
- **Simulação (`--dry-run`)**: valida o perfil e exibe o plano de alterações sem modificar o sistema.
- **Cancelamento**: execuções em andamento podem ser canceladas de forma limpa.
- **Idempotência**: o `ProvisioningCheckpointStore` registra em `%LOCALAPPDATA%\WinProvision\Checkpoints` os instaladores já concluídos por perfil (validade de 7 dias), permitindo pular programas já instalados em execuções subsequentes. Ajustes de registro e sistema são reaplicados com segurança.

### Restrições de segurança do JSON

Para que perfis possam ser compartilhados e versionados sem vazamento de dados, o perfil declarativo v2 **não armazena**:

- Senhas de usuário ou de rede.
- Chaves de produto (`PIDKEY`).
- Tokens de autenticação ou credenciais.
- Imagens embutidas em Base64 (wallpapers são referenciados por caminho local ou hash no cache/repositório).
- Dados específicos de hardware ou máquina.
- Scripts arbitrários embutidos.

> Campos ausentes em `system` e `appearance` não alteram a configuração atual do Windows.

## Referências

- [Unattend e mídia de instalação](unattend-e-midia.md)
- [Referência da CLI](../../uso/cli/referencia-cli.md)
- [Motores e Tools](../pacotes/motores-e-tools.md)
