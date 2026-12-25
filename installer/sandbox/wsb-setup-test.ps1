<#
.SYNOPSIS
    Teste do Setup.exe dentro do Windows Sandbox: instalação silenciosa, reparo, downgrade e desinstalação.
.DESCRIPTION
    Disparado pelo LogonCommand de WinProvision.SetupTest.wsb. Recusa rodar fora do Sandbox.
    Grava setup-result.txt e os logs do Burn na pasta de resultados. Compatível com o Windows PowerShell 5.1.
#>
[CmdletBinding()]
param(
    [string] $BinDir = 'C:\WinProvisionMsi',
    [string] $ResultsDir = 'C:\SmokeResults\setup'
)

$ErrorActionPreference = 'Stop'

# Proteção: este script instala e desinstala software. Só roda na conta do Windows Sandbox.
if ($env:USERNAME -ne 'WDAGUtilityAccount') {
    Write-Error 'Este teste só pode ser executado dentro do Windows Sandbox.'
    exit 2
}

New-Item -ItemType Directory -Force $ResultsDir | Out-Null
$report = Join-Path $ResultsDir 'setup-result.txt'
Remove-Item $report -Force -ErrorAction SilentlyContinue
$failures = 0
$installDir = Join-Path $env:ProgramFiles 'WinProvision Store'
$shortcut = Join-Path $env:PUBLIC 'Desktop\WinProvision Store.lnk'

function Say([string] $Text) { Add-Content $report $Text -Encoding UTF8; Write-Host $Text }

function Get-Entries {
    @(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -like 'WinProvision*' -and $_.SystemComponent -ne 1 })
}

# Cada passo declara o código de saída, quantas entradas devem sobrar no Windows e se o atalho deve existir.
function Step([string] $Name, [string] $Exe, [string] $Arguments, [int] $ExitCode, [int] $Entries, [bool] $WantShortcut) {
    $process = Start-Process $Exe -ArgumentList $Arguments -PassThru
    $null = $process.Handle   # sem isto o PowerShell 5.1 pode devolver ExitCode nulo
    if (-not $process.WaitForExit(300000)) {
        $process.Kill()
        $script:failures++
        Say "[FALHA] $Name | travou"
        return
    }
    $count = @(Get-Entries).Count
    $hasShortcut = Test-Path $shortcut
    $hasApp = Test-Path (Join-Path $installDir 'WinProvision.Gui.exe')
    $ok = $process.ExitCode -eq $ExitCode -and $count -eq $Entries -and $hasShortcut -eq $WantShortcut -and $hasApp -eq ($Entries -eq 1)
    if (-not $ok) { $script:failures++ }
    $tag = if ($ok) { 'OK   ' } else { 'FALHA' }
    Say "[$tag] $Name | exit=$($process.ExitCode) entradas=$count atalho=$hasShortcut app=$hasApp"
}

try {
    $setup = Get-ChildItem $BinDir -Filter 'WinProvision.Store-*-x64-Setup.exe' | Sort-Object Name | Select-Object -First 1
    if (-not $setup) { throw "Nenhum Setup.exe em $BinDir." }
    $log = { param($n) "/log `"$(Join-Path $ResultsDir "$n.log")`"" }

    Step 'instalar em silêncio, com atalho' $setup.FullName "/quiet /norestart DesktopShortcut=1 $(& $log 'install')" 0 1 $true
    Remove-Item (Join-Path $installDir 'winprovision.exe') -Force
    Step 'reparar pelo Setup.exe' $setup.FullName "/repair /quiet /norestart $(& $log 'repair')" 0 1 $true
    if (-not (Test-Path (Join-Path $installDir 'winprovision.exe'))) { $failures++; Say '[FALHA] o reparo não restaurou winprovision.exe' }
    $code = @(Get-Entries)[0].PSChildName
    Step 'reparar pelo Windows (msiexec /fa)' 'msiexec.exe' "/fa $code /qn /norestart" 0 1 $true
    Step 'desinstalar pelo Setup.exe' $setup.FullName "/uninstall /quiet /norestart $(& $log 'uninstall')" 0 0 $false
    Step 'instalar de novo, sem atalho' $setup.FullName "/passive /norestart $(& $log 'passive')" 0 1 $false
    $code = @(Get-Entries)[0].PSChildName
    Step 'desinstalar pelo Windows' 'msiexec.exe' "/x $code /qn /norestart" 0 0 $false
}
catch {
    $failures++
    Say "[FALHA] $_"
}
finally {
    Say $(if ($failures -eq 0) { 'PASSOU' } else { "FALHOU ($failures)" })
}
