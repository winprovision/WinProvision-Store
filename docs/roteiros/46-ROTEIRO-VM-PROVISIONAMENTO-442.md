# Roteiro de teste em VM: provisionamento (BLOCO-442)

Prova, numa instalação real do Windows 11, o que os testes automáticos só simulam: **sem internet no primeiro logon, os programas são instalados quando a rede volta**. Confere também as outras três correções do `[BLOCO-442]` (commit `c0dedf5`).

Feito para ser executado por um agente (Antigravity) neste PC, com **VMware Workstation** e **PowerShell 7** (`pwsh`), sem precisar de administrador.

## Prompt para o Antigravity

```text
Você vai testar o WinProvision.Next em máquinas virtuais. Trabalhe na raiz do repositório
C:\Users\Gabriel\Documents\WinProvision_Store\WinProvision.Next e responda sempre em português do Brasil.

Leia docs/roteiros/46-ROTEIRO-VM-PROVISIONAMENTO-442.md por inteiro e execute na ordem: Preparação, V1, V2, V3, V4 e V5.

Regras:
1. É só teste. Não altere código, testes nem documentos do repositório, não faça commit nem push e não troque de
   branch. Isso vale mais que a regra de commit do CLAUDE.md. Se achar um defeito, descreva-o no relatório.
2. Crie e altere somente a pasta C:\VMs\wp-442 e as VMs WP442-A e WP442-B. A única exceção é
   installer\artifacts, que o build do MSI recria. Não abra, ligue nem altere as outras VMs do PC.
3. Nunca rode "winprovision apply" sem --dry-run, nem o MSI, no Windows do PC. Só dentro da VM.
4. Não marque um item como aprovado sem evidência (saída de comando, trecho de log ou captura de tela).
   O que não der para verificar é "não verificado", com o motivo.
5. Se um cenário falhar, colete as evidências pedidas em "Se algo falhar" e continue nos que não dependem dele.
   Não repita a instalação mais de uma vez e não contorne a falha para o teste passar.
6. Se precisar de mim (tecla de boot, cliques dentro da VM), pare e diga exatamente o que fazer.
7. Não apague as VMs no fim: desligue-as e pergunte.

Ao terminar, grave C:\VMs\wp-442\RELATORIO.md no modelo do roteiro e mostre um resumo: o que passou, o que falhou
e o que não foi verificado.
```

## O que se espera

Se o primeiro logon ficou sem internet e algum programa falhou, o script do `autounattend.xml`:

1. copia só a parte de programas do perfil para `C:\Windows\Setup\Scripts\WinProvisionResume`;
2. cria a tarefa agendada **`WinProvision Resume`**, que roda quando a rede conecta ou no próximo logon;
3. a tarefa instala o que falta, escreve no mesmo log e, com sucesso ou na 3ª tentativa, apaga a pasta e a si mesma.

Tudo fica em `C:\ProgramData\WinProvision\Logs\unattend-first-logon.log`, dentro da VM.

## Preparação

### 1. Conferir o ambiente

- [ ] `git log --oneline -20` contém `c0dedf5`, e `git status --short` não mostra mudanças em `src`.
- [ ] Há pelo menos 100 GB livres em `C:` e nenhuma outra VM ligada (`vmrun list`). As VMs deste roteiro rodam **uma por vez**.
- [ ] `C:\VMs\wp-442` não existe. Se existir, pergunte antes de reaproveitar ou apagar.

### 2. Gerar o MSI

O script apaga o conteúdo anterior de `installer\artifacts` (menos `wsb-results`). Se houver ali algo que não seja saída de build, pergunte antes.

```powershell
pwsh -File installer/build-msi.ps1 -Version 2.0.0
```

- [ ] Existe `installer\artifacts\WinProvision.Store-2.0.0-x64.msi`. **Não use um MSI gerado antes do `c0dedf5`.**

### 3. Funções do laboratório

Grave o bloco abaixo em `C:\VMs\wp-442\lab.ps1`. Em **cada** janela nova, na raiz do repositório, carregue com `. C:\VMs\wp-442\lab.ps1`.

```powershell
$ErrorActionPreference = 'Stop'
$Lab = 'C:\VMs\wp-442'
$Win = 'C:\Users\Gabriel\Documents\Windows11_Client_x64_pt-br_26300_9457.iso'
$Msi = 'installer\artifacts\WinProvision.Store-2.0.0-x64.msi'
$Vmware = "$env:ProgramFiles\VMware\VMware Workstation"
$Log = 'C:\ProgramData\WinProvision\Logs\unattend-first-logon.log'

# Senha descartável da conta Admin da VM: o vmrun não aceita senha vazia.
New-Item -ItemType Directory -Force $Lab | Out-Null
if (-not (Test-Path "$Lab\senha.txt")) { Set-Content "$Lab\senha.txt" ('Wp1' + [guid]::NewGuid().ToString('N').Substring(0, 12)) -NoNewline }
$Senha = Get-Content "$Lab\senha.txt" -Raw

function Vmx([string]$Name) { "$Lab\$Name\$Name.vmx" }

# Pasta de mídia (autounattend.xml, pe.cmd, WinProvision\) e a ISO dela.
function New-Media {
    $cli = 'src\WinProvision.Cli'
    @'
{
  "schemaVersion": 2,
  "metadata": { "name": "Teste VM 442" },
  "appearance": { "theme": { "appsMode": "Dark", "systemMode": "Dark" } },
  "system": { "computerName": "WP-VM-442", "explorer": { "showFileExtensions": true } },
  "software": { "packages": [
    { "provider": "winget", "id": "7zip.7zip" },
    { "provider": "winget", "id": "Notepad++.Notepad++" },
    { "provider": "choco", "id": "jq" }
  ] }
}
'@ | Set-Content "$Lab\perfil.json" -Encoding utf8NoBOM

    Remove-Item "$Lab\plano.json" -ErrorAction Ignore
    dotnet run --project $cli -- unattend plan --preset vm --computer-name WP-VM-442 --out "$Lab\plano.json"
    if ($LASTEXITCODE) { throw 'Falha ao gerar o plano.' }
    $plan = Get-Content "$Lab\plano.json" -Raw | ConvertFrom-Json
    $plan.AccountsAndNetwork.Accounts[0].Password = $Senha
    ConvertTo-Json $plan -Depth 20 | Set-Content "$Lab\plano.json" -Encoding utf8NoBOM

    dotnet run --project $cli -- unattend bundle --plan "$Lab\plano.json" --profile "$Lab\perfil.json" --msi $Msi --out "$Lab\midia"
    if ($LASTEXITCODE) { throw 'Falha ao montar a mídia.' }
    dotnet run --project $cli -- unattend validate "$Lab\midia\autounattend.xml"
    if ($LASTEXITCODE) { throw 'autounattend.xml inválido.' }
    & "$Vmware\mkisofs.exe" -quiet -J -joliet-long -r -V WINPROVISION -o "$Lab\midia.iso" "$Lab\midia"
    if ($LASTEXITCODE) { throw 'Falha ao gerar a ISO.' }
}

# -Offline: a placa de rede existe, mas começa desconectada.
function New-TestVm([string]$Name, [switch]$Offline) {
    if (Test-Path "$Lab\$Name") { throw "$Name já existe." }
    New-Item -ItemType Directory "$Lab\$Name" | Out-Null
    & "$Vmware\vmware-vdiskmanager.exe" -c -s 64GB -a lsilogic -t 0 "$Lab\$Name\disco.vmdk" | Out-Null
    @"
.encoding = "UTF-8"
config.version = "8"
virtualHW.version = "21"
displayName = "$Name"
guestOS = "windows11-64"
firmware = "efi"
uefi.secureBoot.enabled = "FALSE"
memsize = "4096"
numvcpus = "4"
cpuid.coresPerSocket = "4"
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
sata0:1.fileName = "$Lab\midia.iso"
sata0:2.present = "TRUE"
sata0:2.deviceType = "cdrom-image"
sata0:2.fileName = "$Vmware\windows.iso"
usb.present = "TRUE"
usb_xhci.present = "TRUE"
ethernet0.present = "TRUE"
ethernet0.connectionType = "nat"
ethernet0.virtualDev = "e1000e"
ethernet0.startConnected = "$(if ($Offline) { 'FALSE' } else { 'TRUE' })"
"@ | Set-Content (Vmx $Name) -Encoding utf8NoBOM
}

function Vmrun { & "$Vmware\vmrun.exe" -T ws @args; if ($LASTEXITCODE) { throw "vmrun falhou: $($args[0])" } }

# Executa um trecho de PowerShell dentro da VM e devolve a saída.
function Invoke-Guest([string]$Name, [string]$Script) {
    $vmx = Vmx $Name; $id = [guid]::NewGuid().ToString('N')
    $auth = '-gu', 'Admin', '-gp', $Senha
    $in = "$Lab\$id.ps1"; $out = "$Lab\$id.txt"
    Set-Content $in "`$ProgressPreference = 'SilentlyContinue'`n& {`n$Script`n} *>&1 | Out-File 'C:\Users\Public\$id.txt' -Encoding utf8 -Width 300" -Encoding utf8BOM
    try {
        Vmrun @auth CopyFileFromHostToGuest $vmx $in "C:\Users\Public\$id.ps1"
        Vmrun @auth runProgramInGuest $vmx 'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe' '-NoProfile' '-ExecutionPolicy' 'Bypass' '-File' "C:\Users\Public\$id.ps1"
        Vmrun @auth CopyFileFromGuestToHost $vmx "C:\Users\Public\$id.txt" $out
        Get-Content $out
    }
    finally { Remove-Item $in, $out -ErrorAction Ignore }
}

function Set-Network([string]$Name, [bool]$On) {
    Vmrun $(if ($On) { 'connectNamedDevice' } else { 'disconnectNamedDevice' }) (Vmx $Name) ethernet0
}

# Situação da retomada, dos programas e do log.
function Get-State([string]$Name) {
    Invoke-Guest $Name @"
"computador: `$env:COMPUTERNAME"
"elevado: " + ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrators')
"internet: " + [bool](Get-NetConnectionProfile -ErrorAction SilentlyContinue | Where-Object { `$_.IPv4Connectivity -eq 'Internet' -or `$_.IPv6Connectivity -eq 'Internet' })
"tarefa: " + (Get-ScheduledTask -TaskName 'WinProvision Resume' -ErrorAction SilentlyContinue).State
"pasta: " + ((Get-ChildItem 'C:\Windows\Setup\Scripts\WinProvisionResume' -Recurse -ErrorAction SilentlyContinue).Name -join ', ')
"tentativas: " + (Get-Content 'C:\Windows\Setup\Scripts\WinProvisionResume\attempts.txt' -ErrorAction SilentlyContinue)
"7-Zip: " + (Test-Path 'C:\Program Files\7-Zip\7z.exe')
"Notepad++: " + (Test-Path 'C:\Program Files\Notepad++\notepad++.exe')
"jq: " + (Test-Path 'C:\ProgramData\chocolatey\bin\jq.exe')
"--- log ---"
Get-Content '$Log' -Encoding UTF8 -Tail 60 -ErrorAction SilentlyContinue
"@
}
```

### 4. Montar a mídia

```powershell
. C:\VMs\wp-442\lab.ps1; New-Media
```

- [ ] `C:\VMs\wp-442\midia` tem `autounattend.xml`, `pe.cmd`, `WinProvision\winprovision-profile.json` e `WinProvision\WinProvision.Store-2.0.0-x64.msi`.
- [ ] `autounattend.xml` contém `WinProvision Resume`.

`senha.txt`, `plano.json` e a mídia têm a senha descartável da VM. Não os copie para o repositório nem para o relatório.

## V1: Primeiro logon sem internet

```powershell
New-TestVm 'WP442-A' -Offline; Vmrun start (Vmx 'WP442-A') gui
```

Na janela da VM, clique na tela e pressione uma tecla em `Press any key to boot from CD or DVD`. Só na primeira partida: nas reinicializações, **não** pressione nada. Se o tempo passar, use **VM > Power > Power On to Firmware** e escolha `EFI VMware Virtual SATA CDROM Drive (0.0)`.

A instalação apaga o disco virtual sem perguntar e entra sozinha na conta `Admin`. O VMware Tools é instalado no primeiro logon; antes disso o `vmrun` não entra na VM. Repita `Get-State` a cada minuto ou dois, até o log mostrar a linha `winprovision exit code`:

```powershell
Get-State 'WP442-A'
```

- [ ] `computador: WP-VM-442`, já no primeiro logon e sem renomeação pendente.
- [ ] `internet: False`.
- [ ] O log tem `msi exit code: 0`.
- [ ] O log tem `winprovision exit code: 1`: os programas falharam por falta de rede.
- [ ] O log tem `No internet connection: the programs will be installed when the network is available.`
- [ ] `tarefa:` mostra `Ready` ou `Running`. Ela só espera a rede por alguns minutos e sai; `tentativas:` fica vazio.
- [ ] `pasta:` tem `resume.ps1` e `winprovision-profile.json`.
- [ ] 7-Zip, Notepad++ e jq: `False`.
- [ ] O tema escuro foi aplicado mesmo sem rede (`vmrun captureScreen` ou olhando a tela).

Confira a tarefa e o perfil reduzido:

```powershell
Invoke-Guest 'WP442-A' @'
$t = Get-ScheduledTask 'WinProvision Resume'
$t.Triggers | ForEach-Object { $_.CimClass.CimClassName }
$t.Principal | Format-List UserId, LogonType, RunLevel
Get-Content 'C:\Windows\Setup\Scripts\WinProvisionResume\winprovision-profile.json' -Raw
'@
```

- [ ] Dois gatilhos: `MSFT_TaskLogonTrigger` e `MSFT_TaskEventTrigger`; `RunLevel` é `Highest`.
- [ ] O perfil tem `software` e não tem `appearance` nem `system`.

**Antes de conectar a rede**, guarde o estado para o V3:

```powershell
Vmrun snapshot (Vmx 'WP442-A') sem-rede
```

## V2: A rede volta

Não reinicie a VM nem faça logoff: o teste é o gatilho de rede.

```powershell
Set-Network 'WP442-A' $true
```

Se o `vmrun` recusar, peça ao usuário para usar **VM > Removable Devices > Network Adapter > Connect** e anote no relatório. Acompanhe com `Get-State` a cada minuto ou dois, por até 30 minutos.

- [ ] `internet: True`.
- [ ] O log ganha `Resuming the programs (attempt 1).` sem ninguém tocar na VM.
- [ ] O log termina com `winprovision exit code: 0` (ou `3010`).
- [ ] 7-Zip, Notepad++ e jq: `True`.
- [ ] `tarefa:` e `pasta:` vazias: a retomada apagou a tarefa e a pasta.
- [ ] Depois de `Vmrun reset (Vmx 'WP442-A') soft` e novo logon, nada é instalado de novo e o log não ganha outra tentativa.

Guarde o estado para o V5: `Vmrun snapshot (Vmx 'WP442-A') instalado`.

## V3: Desiste depois de 3 tentativas

Volta ao estado sem rede e põe no perfil um programa que não existe.

```powershell
Vmrun revertToSnapshot (Vmx 'WP442-A') sem-rede; Vmrun start (Vmx 'WP442-A') gui
```

```powershell
Invoke-Guest 'WP442-A' @'
$f = 'C:\Windows\Setup\Scripts\WinProvisionResume\winprovision-profile.json'
$p = Get-Content $f -Raw -Encoding UTF8 | ConvertFrom-Json
$p.software.packages += [pscustomobject]@{ provider = 'winget'; id = 'WinProvision.NaoExiste442' }
[IO.File]::WriteAllText($f, (ConvertTo-Json $p -Depth 20))
Select-String 'NaoExiste442' $f
'@
```

Se der acesso negado, abra um PowerShell como administrador **dentro da VM** e rode o mesmo trecho ali.

1. Conecte a rede e espere o log mostrar o fim da tentativa 1 (`winprovision exit code: 1`).
2. Desconecte (`Set-Network 'WP442-A' $false`), espere 15 segundos e conecte de novo. Espere o fim da tentativa 2.
3. Repita para a tentativa 3.

- [ ] Tentativa 1: os três programas reais são instalados, só o inexistente falha e `tentativas: 1`.
- [ ] Tentativa 2: o log mostra os três como já concluídos ou já instalados, sem rodar os instaladores, e `tentativas: 2`.
- [ ] Tentativa 3: ao terminar, `tarefa:` e `pasta:` ficam vazias.

Não reinicie entre as tentativas: o logon também dispara a tarefa e confunde a contagem. Desligue no fim: `Vmrun stop (Vmx 'WP442-A') soft`.

## V4: Controle, com internet desde o início

```powershell
New-TestVm 'WP442-B'; Vmrun start (Vmx 'WP442-B') gui
```

Mesma tecla no boot. Espere `winprovision exit code` no log de `Get-State 'WP442-B'`.

- [ ] `computador: WP-VM-442` e `msi exit code: 0`.
- [ ] `winprovision exit code: 0` (ou `3010`); 7-Zip, Notepad++ e jq: `True`.
- [ ] O log **não** tem `No internet connection`; `tarefa:` e `pasta:` estão vazias.

Se um programa falhar com a internet funcionando, também **não** pode haver tarefa: a retomada é só para falta de rede. Anote qual falhou e o motivo. Desligue a VM no fim.

## V5: Tela do app, dentro da VM

Usa o app instalado na VM, para não mexer nos perfis do PC. Precisa de cliques: se você não controla a tela da VM, passe esta lista ao usuário e registre as respostas dele.

```powershell
Vmrun revertToSnapshot (Vmx 'WP442-A') instalado; Vmrun start (Vmx 'WP442-A') gui
```

Abra o **WinProvision Store** pelo menu Iniciar e vá em **Mais > Provisionamento**.

1. Crie um perfil e, em **2. Instalação**, digite o nome de PC `PC-TELA`, desligue **Pular telas do OOBE** e, em **Gerenciar contas**, defina uma senha de teste para a conta.
2. Feche o app pelo menu **Mais > Sair do WinProvision Store**, abra de novo e volte a esse perfil.
   - [ ] As três escolhas continuam lá.
   - [ ] Em `%LOCALAPPDATA%\WinProvision`, `unattend-plan.dat` existe e não contém a senha em texto legível.
   - [ ] O `.json` do perfil, em `ProvisioningProfiles`, tem `"computerName": "PC-TELA"` e nenhuma senha.
3. Selecione outro perfil.
   - [ ] O nome `PC-TELA` não aparece nele.
4. Volte ao perfil do teste e, em **7. Revisar e Aplicar**, use **Preparar pendrive / pasta zero-touch** com uma pasta vazia da VM. **Não aplique o perfil.**
   - [ ] O app pergunta pelo instalador. Escolha o MSI do DVD `WINPROVISION`, pasta `WinProvision`: ele é copiado para a pasta de destino.
   - [ ] Preparando de novo na **mesma** pasta, o app não pergunta outra vez.
   - [ ] Em outra pasta vazia, recusando a pergunta, a mídia é criada e o app avisa que falta o instalador.
   - [ ] O `autounattend.xml` gerado contém `PC-TELA`.

## Se algo falhar

Guarde em `C:\VMs\wp-442\evidencias\<cenário>`:

- uma captura: `Vmrun -gu Admin -gp $Senha captureScreen (Vmx 'WP442-A') "$Lab\evidencias\V1\tela.png"`;
- a saída completa de `Get-State`;
- o log inteiro e, se a instalação do Windows parou antes da área de trabalho, `C:\Windows\Panther\winprovision-pe.log`;
- o histórico da tarefa: `Get-ScheduledTaskInfo 'WinProvision Resume'` e os eventos 10000 de `Microsoft-Windows-NetworkProfile/Operational`.

| Sintoma | Primeira verificação |
|---|---|
| `vmrun` não entra na VM | O VMware Tools ainda está sendo instalado? O DVD `windows.iso` está conectado? |
| Windows Setup faz perguntas | A ISO `midia.iso` está em `sata0:1` com `autounattend.xml` na raiz? |
| `WinProvision was not found` | O MSI está em `WinProvision\` na mídia? Qual foi o `msi exit code`? |
| Rede volta e nada acontece | `internet:` ficou `True`? Há evento 10000 depois da conexão? Qual o `LastTaskResult`? |

## Relatório

Grave `C:\VMs\wp-442\RELATORIO.md`:

```markdown
# Teste em VM do BLOCO-442

Data, commit testado, SHA-256 do MSI, build do Windows.

| Cenário | Resultado (passou / falhou / não verificado) | Evidência |
|---|---|---|
| V1 Sem internet | | |
| V2 A rede volta | | |
| V3 Três tentativas | | |
| V4 Com internet | | |
| V5 Tela do app | | |

## Falhas
Para cada uma: o que era esperado, o que aconteceu, o trecho do log e a causa provável (dizendo se é hipótese).

## Não verificado
Item e motivo.

## Observações
Qualquer passo feito à mão, repetido ou diferente do roteiro.
```

## Limpeza

Só depois de o usuário confirmar: desligue as VMs, remova-as da biblioteca do Workstation e apague `C:\VMs\wp-442`.
