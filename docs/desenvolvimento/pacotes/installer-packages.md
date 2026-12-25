# Installer Packages (`installer`)

O provedor `installer` integra instaladores Windows convencionais (`.exe` e `.msi`) diretamente ao catálogo, à instalação, ao inventário e à atualização do **WinProvision Store**.

Para uso cotidiano pela interface e pela CLI, consulte [docs/uso/pacotes/gerenciadores-e-fontes.md](../../uso/pacotes/gerenciadores-e-fontes.md).

## Fontes suportadas

Uma fonte (`FeedSource`) pode apontar para:

- **Pasta local** (leitura direta dos arquivos `.exe`/`.msi` e seus manifestos `.json` ao lado).
- **Compartilhamento de rede (UNC)** (ex.: `\\servidor\instaladores`).
- **Servidor HTTPS** (publicado com um arquivo `index.json` na raiz da fonte).

## Geração de índice para publicação HTTPS

Para publicar uma pasta de instaladores como feed web, execute:

```powershell
winprovision pkg-index <pasta>
```

O `FeedIndexWriter` percorre os instaladores da pasta, extrai identificador, nome, versão, arquiteturas e **SHA-256** de cada binário e grava atomicamente o arquivo `index.json` (`version: 1`, lista `windowsPackages`). Instaladores sem argumentos silenciosos conhecidos não entram no índice web até que `"installArguments"` seja declarado no manifesto `.json` correspondente.

## Formato do manifesto `.json` por instalador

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

## Tipos de instalador suportados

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

## Assinatura digital Authenticode

Por padrão, toda fonte exige **assinatura digital Authenticode válida** nos instaladores executados. Quando um ambiente interno precisar aceitar instaladores não assinados de uma fonte específica, a exceção deve ser concedida explicitamente por fonte via **`--allow-unsigned`** (ou pela opção correspondente em **Gerenciadores → Installer packages**).

## Política determinística para instaladores não reconhecidos

Quando um arquivo `.exe` ou `.msi` não informa argumentos silenciosos explicitamente, o **WinProvision Store** segue uma sequência fixa em quatro níveis — **nunca** tentando flags aleatórias em modo silencioso:

1. **Manifesto `.json` ao lado do arquivo**: usa os metadados e argumentos declarados pelo responsável pela fonte.
2. **Índice assinado por prefixo de hash SHA-256**: consulta correspondência exata ou por prefixo de SHA-256 no catálogo assinado.
3. **Detector local de tipo**: inspeciona cabeçalhos PE, seções e metadados de versão (`PeReader`, `MsiDatabase`, `InstallerKinds.Detect`) para identificar empacotadores suportados e aplicar seus parâmetros oficiais.
4. **Instalação interativa apenas pela GUI**: se o instalador continuar sem parâmetros silenciosos confiáveis, a interface gráfica oferece execução interativa acompanhada pelo usuário; a CLI e execuções desassistidas recusam o arquivo com segurança.

## Referências

- [Motores e Tools](motores-e-tools.md)
- [Pacotes Offline](pacotes-offline.md)
- [Referência da CLI](../../uso/cli/referencia-cli.md)
