# Provisionamento e `autounattend.xml`

O **WinProvision Store** unifica a configuração declarativa do Windows, a instalação automatizada de programas e a geração de arquivos de resposta `autounattend.xml` em um único fluxo. O módulo permite tanto aplicar ajustes em um computador já instalado quanto preparar mídias de instalação *zero-touch* (pasta para pendrive ou imagem ISO leve).

Consulte também: [Referência da CLI](uso/cli/referencia-cli.md), [Microsoft Office (ODT)](office.md) e [Installer Packages e Pacotes Offline](installer-packages-e-offline.md).

---

## Jornada Unificada em 7 Etapas (GUI)

Na interface desktop (`WinProvision.Gui.exe`), o assistente de provisionamento conduz todas as decisões em sete etapas sequenciais:

| Etapa | Escopo |
| :--- | :--- |
| **1. Perfis** | Seleção, criação, importação, exportação, exclusão para a Lixeira do Windows e sincronização opcional na nuvem. |
| **2. Instalação** | Idioma do sistema, layout de teclado, edição do Windows, nome do computador, contas locais, chave de produto (opcional) e opção de ignorar requisitos de hardware do Windows 11. |
| **3. Disco e WinPE** | Presets de layout EFI/WinRE, particionamento do disco (GPT/MBR, modo automático ou validação de disco vazio) e inclusão de drivers WinPE extras. |
| **4. Sistema e Privacidade** | Tweaks de registro, limpeza de aplicativos Appx pelo modal *Bloatware*, plano de energia, DNS, caminhos longos (`LongPaths`), política do PowerShell `RemoteSigned`, Windows Terminal, variáveis de ambiente, associações de arquivos via DISM e unidades de rede (sem senhas). |
| **5. Personalização** | Tema claro/escuro/sistema, barra de tarefas com pré-visualização ao vivo (`DesktopPreviewCanvas`), wallpapers locais ou OEM com cache por hash e bloqueio reversível, e opções do Explorador de Arquivos (`HideFileExt`, `Hidden`, `ShowSuperHidden=0` e `LaunchTo`). |
| **6. Software e Office** | Seleção de pacotes com ícones reais, configuração do Microsoft Office pelo modal ODT e suporte à associação de pacotes offline. |
| **7. Revisar e Aplicar** | Validação completa, lista de prontidão, aplicação direta na máquina local, exportação de `autounattend.xml`, criação de pendrive/mídia de instalação ou ISO leve e atalhos para *Histórico* e *Logs*. |

### Fonte única de verdade e persistência

As escolhas compartilhadas entre o perfil declarativo e o plano Unattend (idioma, nome do computador, aparência, opções do Explorador, lista de programas e configuração do Office) são mantidas sincronizadas em uma única fonte de verdade durante toda a edição. O estado local de cada perfil é persistido por usuário no computador.

---

## Perfil Declarativo v2 (`schemaVersion: 2`)

O perfil declarativo é um arquivo JSON puro (`profile.json`) estruturado em quatro seções de topo:

- **`metadata`**: identificação e metadados descritivos do perfil.
- **`appearance`**: tema (`SystemDefault`, `Light`, `Dark`), papel de parede (`None`, `Single`, `Slideshow`, modo de ajuste e opção de bloqueio reversível via `NoChangingWallPaper` em `HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\ActiveDesktop`) e barra de tarefas (alinhamento `Left`/`Center`, caixa de pesquisa `Hidden`/`Icon`/`Box`/`IconAndLabel` e demais ajustes visuais).
- **`system`**: opções do Explorador de Arquivos, `powerPlan` (`Balanced`, `HighPerformance`, `PowerSaver`), `dns` (`Automatic`, `Cloudflare`, `Google`, `Quad9`, `Custom`), `longPaths`, `powerShellExecutionPolicy` (`RemoteSigned`, escopo do usuário atual), `terminal`, `environmentVariables` (`User`/`Machine`), `fileAssociations`, `networkDrives`, `computerName`, `powerTimeouts`, `clock`, `oem` e `tempCleanup`.
- **`software`**: lista de `packages` (provedores `winget`, `choco` ou `store`, com escopo opcional `user` ou `machine`) e bloco opcional `office` (mutuamente exclusivo entre `configurationFile` com `sha256` obrigatório ou parâmetros declarativos como `productId`, `channel`, `languages`, `architecture` e `excludedApps`).

### Validação estrita e execução segura

- **Esquema rígido**: o serializador utiliza `UnmappedMemberHandling = Disallow` e tamanho máximo de 1 MB. Qualquer campo desconhecido ou fora do formato esperado é recusado com a posição exata no JSON, evitando que erros de digitação passem despercebidos.
- **Mesclagem segura do Windows Terminal**: `TerminalSettingsApplier` atualiza apenas as propriedades declaradas no perfil (perfil padrão, esquema de cores, fonte e tamanho) em instalações estáveis, Preview ou sem pacote. Antes de gravar o `settings.json`, o arquivo original é preservado em uma cópia `.bak`.
- **Simulação (`--dry-run`)**: valida o perfil e exibe o plano de alterações sem modificar o sistema.
- **Retomada automática e cancelamento**: quando a instalação ocorre no primeiro logon sem conexão imediata, o mecanismo agenda a retomada automática assim que a rede conectar. Execuções em andamento podem ser canceladas de forma limpa.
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

---

## Receitas por Fase v1 (`schemaVersion: 1`)

Para automação leve orientada a fases de instalação do Windows, o **WinProvision Store** suporta receitas com `schemaVersion: 1` executadas em dois momentos distintos:

1. **`SetupComplete` (`SYSTEM`)**:
   ```powershell
   winprovision apply samples/workstation-profile.json --phase setup-complete
   ```
   Aplica os itens de escopo de máquina (`tweaks` com `scope: "Machine"` em `HKLM` e `appxCleanup` com `scope: "Provisioned"`), grava os itens pendentes do usuário no manifesto `C:\ProgramData\WinProvision\Pending\first-logon.json` e registra uma entrada em `HKLM\Software\Microsoft\Windows\CurrentVersion\RunOnce`.

2. **`FirstLogon` (usuário)**:
   ```powershell
   winprovision apply C:\ProgramData\WinProvision\Pending\first-logon.json --phase first-logon
   ```
   Aplica os itens de escopo do usuário (`tweaks` com `scope: "User"` em `HKCU`, `appxCleanup` com `scope: "CurrentUser"`), instala `packages` e `office` declarados e remove o manifesto pendente quando a etapa é concluída sem falhas.

Em ambas as fases, `appxCleanup` respeita uma *allowlist* interna de pacotes essenciais do sistema operacional, impedindo a remoção acidental de componentes críticos do Windows. Caminhos de registro inseguros são igualmente recusados pelo motor.

Para um exemplo completo de receita e detalhes de cada campo, consulte [samples/README.md](../samples/README.md). O script `scripts/dev/Test-ProvisioningPhases.ps1` permite exercitar o ciclo completo de fases; o parâmetro `-Live` realiza alterações reais no sistema e **deve ser executado exclusivamente em uma máquina virtual descartável com privilégios de Administrador**.

---

## Gerador `autounattend.xml` (`Provisioning.Unattend`)

O gerador produz arquivos de resposta válidos para o Windows Setup, cobrindo os três passes oficiais em sequência: **`windowsPE` → `specialize` → `oobeSystem`**.

### Presets disponíveis

| ID | Descrição |
| :--- | :--- |
| `default` | Instalação por script no disco 0 vazio, conta local `Admin`, remoção recomendada de aplicativos pré-instalados e execução do **WinProvision Store** no primeiro logon. |
| `clean` | Foco em privacidade: remove aplicativos recomendados, desativa sugestões, widgets e pesquisa na web, exibe extensões de arquivo e inicia o Explorador em *Este Computador*. |
| `corporate` | Perfil corporativo: expiração de senha (90 dias), bloqueio de conta configurado, caminhos longos habilitados, atualizações com reinício restrito e **WinProvision Store** no primeiro logon. |
| `vm` | Ambiente de testes/VM: formata o disco 0 sem confirmação, ignora requisitos do Windows 11 e de rede, inclui ferramentas de convidado (VirtualBox, VMware, VirtIO e Parallels) e exibe extensões de arquivo. |

### Recursos técnicos e segurança

- **Codificação de senhas**: `UnattendPasswordEncoder` aplica o formato oficial aceito pelo Windows Setup quando `PlainText=false`, codificando em Base64 a string UTF-16LE da senha concatenada ao sufixo do elemento (`Password` ou `AdministratorPassword`). Trata-se de ofuscação de compatibilidade do Setup, não de criptografia.
- **`LabConfig` completo**: quando a opção de ignorar requisitos do Windows 11 está ativa, o arquivo grava as cinco chaves oficiais (`BypassTPMCheck`, `BypassSecureBootCheck`, `BypassRAMCheck`, `BypassCPUCheck` e `BypassStorageCheck`) em dois comandos compactos dentro de `windowsPE` para respeitar o limite de tamanho por comando do Setup.
- **Script `pe.cmd` e drivers WinPE**: os drivers adicionais configurados são carregados em duas etapas — primeiro com `drvload.exe` antes da execução do `diskpart` (permitindo enxergar controladoras NVMe/RAID/virtuais durante o particionamento) e depois integrados à imagem instalada com `dism.exe /Add-Driver /Image:W:\` após a aplicação da imagem (`Apply-Image`). Entradas interativas no `pe.cmd` são validadas em arquivo auxiliar sem expansão direta de caracteres especiais do `cmd`.
- **Limpeza de `Wifi.xml`**: perfis Wi-Fi embutidos temporariamente para configuração de rede são removidos após a importação para não permanecerem gravados em disco.
- **Validação e importação anti-XXE**: todo XML gerado ou importado passa pelo `UnattendValidator` e por parser com `DtdProcessing = DtdProcessing.Prohibit` e limite de 5 MB (`UnattendXmlImporter`), bloqueando ataques de entidades externas (XXE). Arquivos gerados pelo **WinProvision Store** são reimportados integralmente; arquivos externos ou editados manualmente são interpretados pelos elementos padrão, emitindo avisos quando necessário.
- **Exportação de planos editáveis**: `winprovision unattend plan` grava um JSON editável omitindo segredos (chave de produto, senhas e XML de Wi-Fi), para que sejam adicionados apenas no momento da geração.

### Mídia de instalação e ISO leve

A geração de mídia *zero-touch* (`UnattendMediaBundleBuilder` / `winprovision unattend bundle`) monta uma estrutura pronta para pendrive de instalação ou gravação em ISO leve (`UnattendIsoWriter`):

```text
<raiz-da-midia>/
├── autounattend.xml
├── pe.cmd                              (quando o modo de script WinPE está ativo)
├── $WinPEDriver$/                      (pastas de drivers locais, quando informadas)
└── WinProvision/
    ├── winprovision-profile.json       (perfil declarativo v2 embutido)
    ├── bundle-manifest.json            (inventário completo com tamanho e SHA-256)
    ├── WinProvision.Store-installer.msi (instalador do aplicativo para o primeiro logon)
    └── <assets>                        (wallpapers, XML do Office e anexos referenciados)
```

O `bundle-manifest.json` registra o caminho relativo, o tamanho em bytes e o hash SHA-256 de cada arquivo exportado. Durante o `FirstLogon`, o instalador configura o **WinProvision Store**, aplica o perfil embutido e aciona a retomada automática caso a conexão com a internet ainda não esteja disponível.

### Comandos rápidos da CLI

```powershell
# Listar presets
winprovision unattend presets

# Exportar um plano JSON editável a partir de um preset
winprovision unattend plan --preset corporate --out plano.json

# Gerar o autounattend.xml
winprovision unattend generate --preset vm --out D:\

# Validar um plano ou XML existente
winprovision unattend validate plano.json

# Montar uma pasta/pendrive zero-touch completo
winprovision unattend bundle --preset default --profile perfil.json --msi WinProvision.Store.msi --out E:\
```

Para a lista completa de flags e códigos de saída, consulte [Referência da CLI](uso/cli/referencia-cli.md).
