# Microsoft Office (Office Deployment Tool)

O módulo `Provisioning.Office` permite configurar, baixar para uso offline/LAN, instalar, inventariar e remover o **Microsoft Office** (e produtos adicionais como Visio e Project) diretamente pelo **Office Deployment Tool (ODT)** oficial da Microsoft, com validação estrita de XML e assinatura digital Authenticode em todas as etapas elevadas.

Para detalhes sobre flags globais e formato de saída JSON, consulte a [Referência da CLI](uso/cli/referencia-cli.md).

---

## Provisionamento do ODT (`OdtProvisioner`)

Como o `setup.exe` do ODT é executado com privilégios elevados, o **WinProvision Store** aceita exclusivamente binários com assinatura Authenticode válida emitida por **`Microsoft Corporation`**, independentemente da origem.

A localização e obtenção do ODT seguem uma ordem determinística:

1. **Busca local (somente leitura)**: verifica se um `setup.exe` assinado pela Microsoft já está disponível em:
   - Diretório de instalação do pacote WinGet (`%ProgramW6432%\OfficeDeploymentTool\setup.exe`, `%ProgramFiles%\OfficeDeploymentTool\setup.exe` ou `%ProgramFiles(x86)%\OfficeDeploymentTool\setup.exe`).
   - Pasta `Tools/odt/setup.exe` ao lado do aplicativo.
   - Cache de download oficial em `%LOCALAPPDATA%\WinProvision\OfficeDeploymentTool\setup.exe`.
2. **Instalação via WinGet**: se nenhum `setup.exe` válido for encontrado, solicita ao host a instalação do pacote oficial `Microsoft.OfficeDeploymentTool`.
3. **Download oficial da Microsoft (`OdtOfficialDownload`)**: caso o WinGet não esteja disponível ou não entregue o executável, o módulo baixa o instalador diretamente por **HTTPS** com destino final verificado em `download.microsoft.com`, respeitando o limite máximo de **64 MB**. A assinatura Authenticode da Microsoft é conferida tanto no instalador baixado (antes da extração) quanto no `setup.exe` extraído.

### Modo explícito com hash pinado

Para ambientes corporativos ou pipelines que exigem origem fixa e verificação por hash, informe explicitamente URL HTTPS e SHA-256 pela CLI ou por variáveis de ambiente:

```powershell
# Via argumentos da CLI
winprovision office install --product O365ProPlusRetail --odt-url https://... --odt-sha256 <64-hex>

# Ou via variáveis de ambiente
$env:WINPROVISION_ODT_URL = "https://..."
$env:WINPROVISION_ODT_SHA256 = "<64-hex>"
winprovision office install --product O365ProPlusRetail
```

Quando qualquer uma das duas entradas é informada, ambas tornam-se obrigatórias.

---

## Geração de `configuration.xml` (`OfficeConfigurationBuilder`)

O `OfficeConfigurationBuilder` gera o arquivo `configuration.xml` a partir de um `OfficeDeploymentPlan` e valida todos os valores contra conjuntos estritos de caracteres para impedir injeção de XML.

### Opções suportadas

| Grupo | Propriedades / Atributos XML | Comportamento |
| :--- | :--- | :--- |
| **Produtos** | `ProductId` principal + `AdditionalProducts` | Permite combinar a suíte Office com Visio, Project e outros produtos Click-to-Run, cada um com idiomas e exclusões próprios. |
| **Arquitetura** | `OfficeClientEdition` (`64` ou `32`), `MigrateArch` | Define a arquitetura da instalação e permite migração automática entre 32 e 64 bits. |
| **Canal e versão** | `Channel`, `Version` | Usa o canal padrão do catálogo quando omitido; aceita fixação de versão específica. |
| **Fonte offline/LAN** | `SourcePath` | Aponta para uma pasta local, compartilhamento SMB ou cache LAN para instalação sem download repetido da internet. |
| **Idiomas** | `Languages` | Suporta múltiplos idiomas (por exemplo, `pt-br`, `en-us`, `MatchOS`). Ao menos um idioma é obrigatório. |
| **Exclusões** | `ExcludedApps` | Lista aplicativos da suíte a omitir (como `Access`, `Publisher`, `Teams`, etc.). |
| **Atualizações** | `Updates/@Enabled`, `UpdatePath`, `TargetVersion`, `Deadline` | Controla ativação, origem local/rede, versão-alvo e prazo de aplicação de atualizações. |
| **Interface e logs** | `Display/@Level` (`None`/`Full`), `AcceptEULA="TRUE"`, `Logging` (`Standard`/`Off`, `Path`) | Execução silenciosa por padrão; geração opcional de logs em pasta configurada. |
| **Execução e barra** | `FORCEAPPSHUTDOWN`, `PinIconsToTaskbar` | `PinIconsToTaskbar` é **sempre gravado explicitamente** (`TRUE` ou `FALSE`), evitando o comportamento implícito de ativação do ODT quando omitido. |
| **Remoção MSI** | `RemoveMSI` e `IgnoreProduct` | Remove versões MSI anteriores do Office, preservando produtos listados em `IgnoreProduct`. |
| **Licenciamento** | `SharedComputerLicensing`, `AUTOACTIVATE`, `PIDKEY` | A chave de produto é validada no formato `XXXXX-XXXXX-XXXXX-XXXXX-XXXXX` (5 grupos de 5 caracteres alfanuméricos ASCII) e **nunca é gravada em logs ou mensagens de erro**. |

### Arquivo `configuration.xml` externo (`--config`)

O comando também aceita um `configuration.xml` pronto por meio de `--config <caminho>`. Ao carregar o arquivo:

- O tamanho máximo permitido é de **1 MB**.
- O parser XML opera com `DtdProcessing = DtdProcessing.Prohibit` e `XmlResolver = null` (proteção anti-XXE).
- O elemento raiz deve ser `<Configuration>` e, para operações de download, `<Add>` deve existir (com `--out` atualizando `Add/@SourcePath`).

---

## Detecção e Remoção em 2 Camadas

### Inventário somente leitura (`OfficeInventory`)

O `OfficeInventory` consulta exclusivamente chaves somente leitura em `HKLM\SOFTWARE\Microsoft\Office\ClickToRun\Configuration` (e entradas de desinstalação correspondentes) para identificar os produtos instalados, versão, arquitetura, idioma e aplicativos excluídos — sem alterar o registro nem disparar processos do Office.

### Remoção padrão e completa (`OfficeUninstaller`)

A desinstalação opera em duas camadas independentes, ambas executadas com elevação e apenas com executáveis assinados por **`Microsoft Corporation`**:

1. **Camada padrão**: executa a string de desinstalação registrada do `OfficeClickToRun.exe` (tempo limite de 1 hora), aguardando a estabilização das chaves de registro após o término.
2. **Camada completa opcional (`--aggressive`)**: quando a desinstalação padrão falha ou deixa resíduos de uma instalação Click-to-Run, o módulo utiliza o cenário `OfficeScrubScenario` do **`GetHelpCmd`** oficial da Microsoft (`https://aka.ms/SaRA_EnterpriseVersionFiles`, com destino final validado em `download.microsoft.com`, limite de **256 MB** e verificação Authenticode). O pacote é mantido em cache local em `%LOCALAPPDATA%\WinProvision\GetHelpCmd\GetHelpCmd.zip` por **60 dias** e sempre extraído em uma pasta nova e isolada antes da execução.

---

## Uso na Interface Gráfica (GUI)

Na página **Office** da interface desktop:

- **Tela principal**: seleção da suíte e produtos adicionais, arquitetura, canal, idiomas, aplicativos excluídos e painel *Neste computador* exibindo as instalações detectadas e ações de manutenção/remoção.
- **Modal *Opções avançadas***: configuração de `SourcePath`, política de atualizações, remoção de versões MSI anteriores, `ForceAppShutdown`, `PinIconsToTaskbar`, licenciamento compartilhado, ativação automática e logs.
- **Modal *Prévia XML***: visualização imediata e cópia/exportação do `configuration.xml` validado antes de baixar ou instalar.

---

## Comandos da CLI

```powershell
# Verificar ou instalar o Office Deployment Tool (ODT)
winprovision office odt status
winprovision office odt install

# Exportar apenas o configuration.xml validado
winprovision office export-xml --product O365ProPlusRetail --lang pt-br --exclude Access,Publisher --out .\configuration.xml

# Baixar arquivos de instalação para cache offline/LAN
winprovision office download --product O365ProPlusRetail --lang pt-br --channel Current --arch 64 --out D:\OfficeCache

# Instalar usando opções declarativas
winprovision office install --product O365ProPlusRetail --add-product VisioProRetail --lang pt-br --remove-msi --force-shutdown

# Instalar ou baixar usando um configuration.xml existente
winprovision office install --config .\configuration.xml
winprovision office download --config .\configuration.xml --out D:\OfficeCache

# Remover o Office (padrão ou completa com GetHelpCmd)
winprovision office uninstall
winprovision office uninstall --aggressive
```

Flags adicionais suportadas em `install`, `download` e `export-xml`: `--version`, `--migrate-arch`, `--display full|none`, `--pin-taskbar`, `--logging standard|off`, `--log-path`, `--shared-licensing`, `--auto-activate`, `--no-updates`, `--update-path`, `--target-version`, `--odt-url` e `--odt-sha256`.

Para detalhes de códigos de saída e saída estruturada (`--json`), consulte a [Referência da CLI](uso/cli/referencia-cli.md).
