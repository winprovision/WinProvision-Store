# Installer Packages e Pacotes Offline

O **WinProvision Store** suporta fontes próprias de instaladores `.exe` e `.msi` (provedor `installer`) e a criação/instalação de **pacotes offline em ZIP** com verificação criptográfica de integridade, prontos para redes isoladas ou máquinas sem acesso à internet.

Consulte também: [Referência da CLI](uso/cli/referencia-cli.md), [Motores e Pasta `Tools/`](motores-e-tools.md) e [Provisionamento e `autounattend.xml`](provisionamento-e-unattend.md).

---

## Installer Packages (`installer`)

O provedor `installer` integra instaladores Windows convencionais diretamente ao catálogo, à instalação, ao inventário e à atualização do **WinProvision Store**.

### Fontes suportadas

Uma fonte (`FeedSource`) pode apontar para:

- **Pasta local** (leitura direta dos arquivos `.exe`/`.msi` e seus manifestos `.json` ao lado).
- **Compartilhamento de rede (UNC)** (ex.: `\\servidor\instaladores`).
- **Servidor HTTPS** (publicado com um arquivo `index.json` na raiz da fonte).

### Geração de índice para publicação HTTPS

Para publicar uma pasta de instaladores como feed web, execute:

```powershell
winprovision pkg-index <pasta>
```

O `FeedIndexWriter` percorre os instaladores da pasta, extrai identificador, nome, versão, arquiteturas e **SHA-256** de cada binário e grava atomicamente o arquivo `index.json` (`version: 1`, lista `windowsPackages`). Instaladores sem argumentos silenciosos conhecidos não entram no índice web até que `"installArguments"` seja declarado no manifesto `.json` correspondente.

### Formato do manifesto `.json` por instalador

Ao lado de qualquer instalador (ex.: `MeuApp-1.2.0.exe`), é possível manter um arquivo com o mesmo nome e extensão `.json` (`MeuApp-1.2.0.json`, limite de 64 KB) descrevendo metadados e parâmetros de execução:

```json
{
  "id": "Empresa.MeuApp",
  "name": "Meu Aplicativo",
  "version": "1.2.0",
  "architectures": ["x64"],
  "installer": "inno",
  "publisher": "Empresa Exemplo",
  "productCode": "{00000000-0000-0000-0000-000000000000}",
  "upgradeCode": "{00000000-0000-0000-0000-000000000000}",
  "uninstallKey": "MeuApp_is1",
  "displayName": "Meu Aplicativo",
  "installArguments": "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-",
  "uninstallArguments": "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
  "customArguments": null,
  "scope": "machine",
  "successCodes": [0],
  "rebootCodes": [3010]
}
```

### Tipos de instalador suportados

O ecossistema `installer` contempla os principais empacotadores Windows:

| Tipo | Descrição | Argumentos silenciosos padrão (quando detectado) |
| :--- | :--- | :--- |
| `msi` | Windows Installer (`.msi`) | `/qn /norestart` |
| `wix` / `burn` | Pacote WiX Burn (`.exe`, seção `.wixburn`) | `/quiet /norestart` |
| `inno` | Inno Setup (`.exe`) | `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-` |
| `nullsoft` (`nsis`) | Nullsoft Scriptable Install System (`.exe`) | `/S` |
| `installshield` | InstallShield (`.exe`) | Exige declaração no manifesto quando aplicável |
| `wise` | Wise Installer (`.exe`) | Exige declaração no manifesto ou índice |
| `squirrel` | Squirrel.Windows (`.exe`) | Exige declaração no manifesto ou índice |
| `exe` | Instalador executável genérico (`.exe`) | Exige declaração no manifesto ou índice |

### Assinatura digital Authenticode

Por padrão, toda fonte exige **assinatura digital Authenticode válida** nos instaladores executados. Quando um ambiente interno precisar aceitar instaladores não assinados de uma fonte específica, a exceção deve ser concedida explicitamente por fonte via **`--allow-unsigned`**.

### Política determinística para instaladores não reconhecidos

Quando um arquivo `.exe` ou `.msi` não informa argumentos silenciosos explicitamente, o **WinProvision Store** segue uma sequência fixa em quatro níveis — **nunca** tentando flags aleatórias em modo silencioso:

1. **Manifesto `.json` ao lado do arquivo**: usa os metadados e argumentos declarados pelo responsável pela fonte.
2. **Índice assinado por prefixo de hash SHA-256**: consulta correspondência exata ou por prefixo de SHA-256 no catálogo assinado.
3. **Detector local de tipo**: inspeciona cabeçalhos PE, seções e metadados de versão (`PeReader`, `MsiDatabase`, `InstallerKinds.Detect`) para identificar empacotadores suportados e aplicar seus parâmetros oficiais.
4. **Instalação interativa apenas pela GUI**: se o instalador continuar sem parâmetros silenciosos confiáveis, a interface gráfica oferece execução interativa acompanhada pelo usuário; a CLI e execuções desassistidas recusam o arquivo com segurança.

---

## Pacote Offline em ZIP (`Extensions.OfflinePackage`)

O módulo `Extensions.OfflinePackage` permite empacotar uma coleção `.ubundle` inteira em um arquivo `.zip` autoverificável para instalação em computadores sem conexão com a internet.

### Exportação

Pela **GUI** (página *Coleções* → exportar pacote offline) ou pela **CLI**:

```powershell
winprovision offline export <colecao.ubundle> <saida.zip>
```

Cada instalador e suas dependências são baixados, convertidos para o formato de manifesto `.json` ao lado do binário (quando oriundos de manifestos YAML do WinGet) e organizados em pastas individuais. Se nenhum pacote puder ser preparado, nenhum `.zip` é gravado.

### Estrutura do arquivo `.zip`

Os instaladores e manifestos são gravados **sem compressão** (`NoCompression`, pois binários de instalação já chegam compactados e isso acelera a geração e leitura). Apenas a pasta opcional `app/` utiliza compressão `Optimal`.

```text
<pacote>.zip
├── offline.json                        # Índice com versão, data, ordem, dependências, SHA-256 e itens excluídos
├── LEIA-ME.txt                         # Instruções de uso, lista incluída e eventuais itens ignorados
├── instaladores/
│   └── 0001/
│       ├── <binario>.exe|.msi          # Instalador principal
│       ├── <binario>.json              # Manifesto lateral com metadados e argumentos
│       └── Dependencies/               # Dependências em subpastas numeradas (instaladas antes do pacote)
│           └── 01/
│               ├── <dep>.exe|.msi
│               └── <dep>.json
├── app/                                # Modo autônomo (presente quando empacotado com build NativeAOT)
│   ├── winprovision.exe                # CLI NativeAOT (roda sem runtime .NET instalado)
│   └── Tools/gsudo/                    # WinProvision Elevator.exe (MIT)
└── Instalar.cmd                        # Atalho do modo autônomo (repassa --yes e --allow-unsigned)
```

No **modo autônomo**, o destinatário só precisa extrair o ZIP em uma pasta e executar `Instalar.cmd`, mesmo que o **WinProvision Store** não esteja instalado no computador.

---

## Instalação Offline (`winprovision offline install`)

```powershell
winprovision offline install <zip|pasta> [--yes] [--allow-unsigned] [--phase setup-complete|first-logon|interactive]
```

### Garantias de segurança e confiabilidade

- **Validação prévia de integridade**: todos os hashes **SHA-256** registrados em `offline.json` são verificados antes de executar o primeiro instalador.
- **Proteção contra *path traversal***: caminhos relativos do índice e da extração são validados para impedir escrita fora do diretório de trabalho.
- **Conferência de assinatura Authenticode**: antes da execução, cada instalador e dependência tem seu assinante exibido. Itens sem assinatura são pulados, a menos que o usuário confirme interativamente ou informe `--allow-unsigned`.
- **Ordem de dependências**: cada dependência é instalada uma única vez (mesmo quando compartilhada por vários pacotes). Se uma dependência falhar, os pacotes que dependem dela são pulados sem interromper os demais itens independentes.
- **Idempotência**: o inspetor compara cada arquivo com os programas já instalados no computador e pula pacotes já presentes em versão igual ou superior.
- **Tratamento de reinicialização (`3010`)**: o código de saída `3010` é reconhecido como sucesso com reinicialização pendente, preservando o agendamento dos itens restantes.

### Execução por fases offline

Em implantações automatizadas do Windows, a instalação offline separa itens de máquina e itens por usuário:

| Fase | Contexto | Comportamento |
| :--- | :--- | :--- |
| **`setup-complete`** | `SYSTEM` | Instala dependências e pacotes de máquina (ou sem escopo explícito). Antes do primeiro instalador, agenda os pacotes `per-user` em `HKLM\Software\Microsoft\Windows\CurrentVersion\RunOnce` (respeitando o limite de 260 caracteres do Windows). |
| **`first-logon`** | Usuário | Instala exclusivamente pacotes por usuário. Como o `RunOnce` da máquina inicia elevado em contas administradoras, o comando cria e dispara a tarefa agendada `\WinProvision\OfflineFirstLogon` (`FirstLogonTask`) com `RunLevel = LeastPrivilege` e `LogonType = InteractiveToken` (adicionando `--relaunched`), garantindo que instaladores por usuário não herdem privilégios de administrador. |
| **`interactive`** (ou omitida) | Sessão atual | Executa todos os itens aplicáveis na ordem planejada (com confirmação interativa se `--yes` não for informado). |

> Em caminhos muito extensos que ultrapassem o limite de 260 caracteres do `RunOnce`, extraia o pacote offline em uma pasta mais curta (por exemplo, `C:\Offline\`).
