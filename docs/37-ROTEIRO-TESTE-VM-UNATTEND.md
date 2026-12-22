# Roteiro de teste em VM — `pe.cmd` (BLOCO-333 a 346)

Valida no Windows PE real o que os testes automáticos só simulam: `diskpart`, DISM, `bcdboot`, a escolha do disco, as recusas e o prompt de erro.

Usa **VMware Workstation, UEFI**, sem precisar de administrador no PC. Os comandos só criam arquivos na pasta de teste e VMs com prefixo `WP-`.

| Cenário | Situação |
|---|---|
| A — instalação em disco vazio | passou (BLOCO-339) |
| B — disco já usado | passou (BLOCO-341) |
| C — escolha do disco | instalação completa passou no BLOCO-341; lista, recusa e `Q` passaram no BLOCO-343 (até a confirmação `ERASE`) |
| D — imagem dividida (`.swm`) | instalação completa passou com o `pe.cmd` do BLOCO-343 (duas partes, nenhum `WARNING`) |
| D — variante `install.esd` | instalação completa passou; `/Apply-Image` leu `install.esd`, nenhum `WARNING` no log do PE |
| E — interface | **nunca executado** |
| BIOS, TPM/Secure Boot, ISO em outro idioma | **sem roteiro e sem teste** |

Ambiente conferido: ISO oficial Windows 11 pt-BR, build 26300, Secure Boot desligado, sem TPM.

## 0. Preparação (uma vez por janela do PowerShell)

Rode na raiz do repositório e ajuste o caminho da ISO.

```powershell
$Win = 'D:\ISOs\Win11.iso'
$Lab = 'C:\VMs\wp-teste'
$Vmware = "${env:ProgramFiles}\VMware\VMware Workstation"
if (-not (Test-Path "$Vmware\vmrun.exe")) { $Vmware = "${env:ProgramFiles(x86)}\VMware\VMware Workstation" }
New-Item -ItemType Directory -Force $Lab | Out-Null
```

Função que grava o `autounattend.xml` em uma ISO:

```powershell
function New-AnswerIso([string]$Xml, [string]$Iso) {
    $image = New-Object -ComObject IMAPI2FS.MsftFileSystemImage
    $image.FileSystemsToCreate = 3   # ISO9660 + Joliet
    $folder = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid())
    New-Item -ItemType Directory $folder | Out-Null
    Copy-Item $Xml (Join-Path $folder 'autounattend.xml')
    $image.Root.AddTree($folder, $false)
    $stream = $image.CreateResultImage().ImageStream
    if (-not ('IsoFile' -as [type])) {
        Add-Type -TypeDefinition @'
using System; using System.IO; using System.Runtime.InteropServices.ComTypes;
public static class IsoFile {
    public static void Save(object source, string path) {
        var input = (IStream)source; var buffer = new byte[65536];
        var read = System.Runtime.InteropServices.Marshal.AllocHGlobal(4);
        try {
            using (var output = File.Create(path)) {
                while (true) {
                    input.Read(buffer, buffer.Length, read);
                    var count = System.Runtime.InteropServices.Marshal.ReadInt32(read);
                    if (count == 0) break;
                    output.Write(buffer, 0, count);
                }
            }
        } finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(read); }
    }
}
'@
    }
    [IsoFile]::Save($stream, $Iso)
    Remove-Item $folder -Recurse -Force
}
```

Arquivos de resposta: um com disco fixo (preset `default`) e um que pergunta o disco.

```powershell
dotnet run --project src/WinProvision.Cli -- unattend generate --preset default --out "$Lab\fixo.xml"
```

```powershell
dotnet run --project src/WinProvision.Cli -- unattend generate --preset default --ask-disk --out "$Lab\perguntar.xml"
```

```powershell
New-AnswerIso "$Lab\fixo.xml" "$Lab\fixo.iso"; New-AnswerIso "$Lab\perguntar.xml" "$Lab\perguntar.iso"
```

Função que cria a VM. `-ComMidia` acrescenta o segundo disco do Cenário C.

```powershell
function New-TestVm([string]$Name, [string]$Answer, [switch]$ComMidia) {
    $dir = "$Lab\$Name"
    New-Item -ItemType Directory -Force $dir | Out-Null
    & "$Vmware\vmware-vdiskmanager.exe" -c -s 64GB -a lsilogic -t 0 "$dir\disco.vmdk"
    Copy-Item "$Lab\$Answer" "$dir\resposta.iso"
    $vmx = @"
.encoding = "UTF-8"
config.version = "8"
virtualHW.version = "21"
displayName = "$Name"
guestOS = "windows11-64"
firmware = "efi"
uefi.secureBoot.enabled = "FALSE"
memsize = "4096"
numvcpus = "4"
pciBridge0.present = "TRUE"
pciBridge4.present = "TRUE"
pciBridge4.virtualDev = "pcieRootPort"
pciBridge4.functions = "8"
nvme0.present = "TRUE"
nvme0:0.present = "TRUE"
nvme0:0.fileName = "disco.vmdk"
sata0.present = "TRUE"
sata0:0.present = "TRUE"
sata0:0.deviceType = "cdrom-image"
sata0:0.fileName = "$Win"
sata0:1.present = "TRUE"
sata0:1.deviceType = "cdrom-image"
sata0:1.fileName = "resposta.iso"
usb.present = "TRUE"
usb_xhci.present = "TRUE"
ethernet0.present = "TRUE"
ethernet0.connectionType = "nat"
ethernet0.virtualDev = "e1000e"
"@
    if ($ComMidia) {
        & "$Vmware\vmware-vdiskmanager.exe" -c -s 16GB -a lsilogic -t 0 "$dir\midia.vmdk"
        $vmx += "`nnvme0:1.present = `"TRUE`"`nnvme0:1.fileName = `"midia.vmdk`""
    }
    Set-Content "$dir\$Name.vmx" $vmx -Encoding utf8NoBOM
}
```

Para ligar, abra o `.vmx` no Workstation e use **Power On**; clique dentro da tela e pressione uma tecla quando aparecer `Press any key to boot from CD or DVD`.

Quando o disco já tem Windows (ou se a tecla passar do tempo), use **VM > Power > Power On to Firmware** e escolha `EFI VMware Virtual SATA CDROM Drive (0.0)`. Evite desligar à força durante o boot do Windows: ele passa a abrir a tela de recuperação.

## Cenário A — Instalação limpa em disco vazio

```powershell
New-TestVm 'WP-A' 'fixo.iso'
```

- [ ] As etapas `[1/6]` a `[6/6]` aparecem em ordem.
- [ ] Nenhuma pergunta; a VM reinicia sozinha e chega à área de trabalho com a conta `Admin`.
- [ ] Existem `C:\Windows\Panther\winprovision-pe.log` e `winprovision-dism.log`.
- [ ] O log não tem linhas `WARNING` (se tiver, anote quais).
- [ ] No Gerenciamento de Disco há EFI, Windows e recuperação.
- [ ] Em um prompt elevado, `reagentc /info` mostra o WinRE habilitado.

`FirstLogon` registra que o WinProvision não foi encontrado: é esperado, porque a mídia não leva o MSI.

## Cenário B — Disco já usado (erro fatal)

Com a `WP-A` instalada, desligue pelo menu Iniciar e ligue de novo pela mídia (**Power On to Firmware**).

- [ ] Para com `Fatal error: Disk 0 is not empty.`
- [ ] Ao pressionar uma tecla, abre um prompt; `type X:\winprovision-pe.log` mostra a linha `FATAL`.
- [ ] Desligando e iniciando pelo disco, o Windows anterior continua intacto.

## Cenário C — Escolha do disco e recusa da mídia

O segundo disco recebe uma cópia da imagem e faz o papel de pendrive de instalação.

```powershell
New-TestVm 'WP-C' 'perguntar.iso' -ComMidia
```

### C.1 Preparar o disco de mídia (dentro do PE)

Inicie pela mídia. Na primeira pergunta (`Disk number:`), aperte **Shift+F10** e rode `diskpart`:

```text
select disk 1
clean
convert gpt
create partition primary
format quick fs=ntfs
assign letter=M
list volume
exit
```

`list volume` mostra a letra do DVD do Windows (abaixo, `D:`). Ainda no prompt:

```text
mkdir M:\sources
copy D:\sources\install.wim M:\sources\
```

Se a ISO tiver `install.esd`, troque o nome. Depois reinicie a VM e entre de novo pela mídia: a imagem passa a ser lida do disco 1.

### C.2 Lista e respostas

- [ ] Cada disco aparece com modelo, tipo e volumes; o disco 1 traz `NOT AVAILABLE: holds the installation media`.

| Digite | Esperado |
|---|---|
| `abc`, `a&b` ou `"` | a pergunta repete, sem erro |
| `9` | `Disk 9 could not be read.` |
| `1` | `Disk 1 holds the installation media.`, visível acima da pergunta |
| `0`, depois `nao` | mostra os detalhes e volta à lista |
| `q` | reinicia sem alterar nenhum disco |
| `0`, depois `erase` (entrando de novo pela mídia) | particiona o disco 0 e instala |

- [ ] Todas as respostas se comportam como na tabela.
- [ ] O Windows instalado inicia e o disco 1 continua com `sources\`.

Se o disco 1 **for aceito**, não confirme com `ERASE`. Em um prompt (Shift+F10), rode `echo list volume > X:\v.txt` e `diskpart /s X:\v.txt`, e anote a saída: a recusa depende da letra que o PE deu à mídia.

## Cenário D — Imagem dividida (`.swm`)

Repita o Cenário C com o nome `WP-D`, trocando o `copy` por:

```text
dism /Split-Image /ImageFile:D:\sources\install.wim /SWMFile:M:\sources\install.swm /FileSize:3800
```

No disco, escolha `0` e confirme com `erase`.

- [ ] Instala até a área de trabalho.
- [ ] No Windows instalado, `findstr /i install.swm C:\Windows\Panther\winprovision-dism.log` encontra linhas.

Para `.esd` sem uma ISO própria, converta no Windows PE (Shift+F10), com a mídia no disco 1. Leva cerca de 30 minutos e precisa de área temporária no disco, porque a unidade `X:` é pequena demais (erro 112):

```text
mkdir M:\scratch
dism /ScratchDir:M:\scratch /Export-Image /SourceImageFile:D:\sources\install.wim /SourceName:"Windows 11 Pro" /DestinationImageFile:M:\sources\install.esd /Compress:recovery /CheckIntegrity
```

Apague os `.wim` e `.swm` do disco 1, reinicie a VM e instale. No Windows instalado, `findstr install.esd C:\Windows\Panther\winprovision-dism.log` deve encontrar linhas.

## Cenário E — Interface (no Windows do seu PC)

Abra o aplicativo, vá em Provisionamento, etapa **Instalação**, nos temas claro e escuro.

- [ ] O cartão "O que vai acontecer" muda ao alternar "Perguntar" e "Automático".
- [ ] Com um nome de computador `1234`, o erro aparece na lista; o clique abre a aba "Geral".
- [ ] "Prévia do pe.cmd" mostra o script legível e some com o modo interativo.
- [ ] A lista de avisos não empurra os cartões para fora da tela em janela pequena.

## Limpeza

Desligue as VMs e apague a pasta de cada uma (`C:\VMs\wp-teste\WP-*`). Se abriu alguma no Workstation, remova-a antes da biblioteca. Não grave ISOs, discos ou logs de VM no repositório.

## Relatório

Para cada cenário: passou ou falhou, a última linha `[n/6]` exibida e, em caso de falha, o `winprovision-pe.log` (e o `winprovision-dism.log`, se existir).
