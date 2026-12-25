<#
.SYNOPSIS
    Teste amplo da CLI e do provisionamento dentro do Windows Sandbox.
.DESCRIPTION
    Disparado pelo LogonCommand de WinProvision.CliTest.wsb. Instala o MSI, exercita os comandos,
    confere os efeitos no sistema e desinstala. Precisa de rede para os motores de pacotes.
    Recusa rodar fora do Sandbox. Compatível com o Windows PowerShell 5.1.
#>
[CmdletBinding()]
param(
    [string] $MsiDir = 'C:\WinProvisionMsi',
    [string] $ResultsDir = 'C:\SmokeResults'
)

$ErrorActionPreference = 'Stop'

# Proteção: este script muda o sistema inteiro. Só roda na conta do Windows Sandbox.
if ($env:USERNAME -ne 'WDAGUtilityAccount') {
    Write-Error 'Este teste só pode ser executado dentro do Windows Sandbox.'
    exit 2
}

$out = Join-Path $ResultsDir 'cli'
$work = 'C:\Work'
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $out, $work, "$work\lan", "$work\lanout", "$work\unattend" | Out-Null
Set-Location $work

$installDir = Join-Path $env:ProgramFiles 'WinProvision Store'
$cli = Join-Path $installDir 'winprovision.exe'
$checks = New-Object System.Collections.ArrayList
$script:seq = 0

function Add-Check([string] $Area, [string] $Name, [bool] $Passed, [string] $Detail = '') {
    [void] $checks.Add([pscustomobject]@{ area = $Area; name = $Name; passed = $Passed; detail = $Detail })
    $tag = if ($Passed) { 'OK   ' } else { 'FALHA' }
    $line = "[$tag] ($Area) $Name $Detail".TrimEnd()
    Write-Host $line
    Add-Content (Join-Path $out 'summary.txt') $line -Encoding UTF8
}

# Roda a CLI, grava a saída e confere o código de saída e, se pedido, um trecho da saída.
function Invoke-Cli([string] $Area, [string] $Arguments, [int[]] $Expected = @(0), [string] $Match = '', [int] $TimeoutSec = 120) {
    $script:seq++
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $cli
    $info.Arguments = $Arguments
    $info.WorkingDirectory = $work
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $info.StandardErrorEncoding = [System.Text.Encoding]::UTF8
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $p = [System.Diagnostics.Process]::Start($info)
    $p.StandardInput.Close()
    $stdout = $p.StandardOutput.ReadToEndAsync()
    $stderr = $p.StandardError.ReadToEndAsync()
    $finished = $p.WaitForExit($TimeoutSec * 1000)
    if (-not $finished) { & taskkill.exe /T /F /PID $p.Id | Out-Null; $null = $p.WaitForExit(10000) }
    $text = ''
    if ($stdout.Wait(10000)) { $text += $stdout.Result }
    if ($stderr.Wait(10000)) { $text += $stderr.Result }
    $code = if ($finished) { $p.ExitCode } else { 'timeout' }

    $slug = ($Arguments -replace '[^A-Za-z0-9]+', '-').Trim('-')
    if ($slug.Length -gt 60) { $slug = $slug.Substring(0, 60) }
    $log = '{0:d3}-{1}.log' -f $script:seq, $slug
    Set-Content (Join-Path $out $log) "> winprovision $Arguments`r`nexit: $code`r`n`r`n$text" -Encoding UTF8

    $passed = $finished -and ($Expected -contains $p.ExitCode) -and ($Match -eq '' -or $text -match $Match)
    Add-Check $Area "winprovision $Arguments" $passed ("exit $code, {0:n1}s, $log" -f $watch.Elapsed.TotalSeconds)
    $text
}

function Test-Effect([string] $Area, [string] $Name, [scriptblock] $Test) {
    try { $value = & $Test; Add-Check $Area $Name ([bool] $value) }
    catch { Add-Check $Area $Name $false $_.Exception.Message }
}

function Get-Reg([string] $Path, [string] $Name) { (Get-ItemProperty $Path -Name $Name -ErrorAction Stop).$Name }

function Invoke-Section([string] $Name, [scriptblock] $Body) {
    Write-Host "`n=== $Name ===" -ForegroundColor Cyan
    try { & $Body } catch { Add-Check $Name 'seção interrompida' $false $_.Exception.Message }
}

function Set-Json([string] $Path, $Value) {
    [System.IO.File]::WriteAllText($Path, (ConvertTo-Json $Value -Depth 8))
}

$msi = Get-ChildItem $MsiDir -Filter 'WinProvision.Store-*-x64.msi' | Sort-Object LastWriteTime | Select-Object -Last 1

Invoke-Section 'instalacao' {
    $p = Start-Process msiexec.exe -ArgumentList "/i `"$($msi.FullName)`" /qn /norestart /l*v `"$out\install.log`"" -PassThru -Wait
    Add-Check 'instalacao' 'msiexec /i' ($p.ExitCode -eq 0) "exit $($p.ExitCode)"
}

Invoke-Section 'geral' {
    $null = Invoke-Cli 'geral' '--version' -Match '\d+\.\d+\.\d+'
    $null = Invoke-Cli 'geral' '--version --json' -Match '\{'
    $null = Invoke-Cli 'geral' '--help'
    foreach ($verb in 'search', 'show', 'list', 'updates', 'install', 'upgrade', 'uninstall', 'source', 'export', 'import',
        'config', 'schedule', 'self-update', 'backup', 'lan', 'office', 'unattend', 'doctor', 'logs', 'bootstrap', 'error', 'apply', 'profile', 'completion') {
        $null = Invoke-Cli 'ajuda' "$verb --help" -Match "winprovision $verb"
    }
    $null = Invoke-Cli 'sintaxe' 'comando-inexistente' -Expected 2
    $null = Invoke-Cli 'sintaxe' 'search' -Expected 2
    $null = Invoke-Cli 'sintaxe' 'install 7zip --silent --interactive' -Expected 2
    $null = Invoke-Cli 'sintaxe' 'list --source xyz' -Expected 2
    $null = Invoke-Cli 'sintaxe' 'config get chave.inexistente' -Expected 2
    $null = Invoke-Cli 'geral' 'error 0x80070005'
    $null = Invoke-Cli 'geral' 'completion powershell' -Match 'Register-ArgumentCompleter'
    $null = Invoke-Cli 'geral' 'doctor' -Expected 0, 1
    $null = Invoke-Cli 'geral' 'doctor --json' -Expected 0, 1 -Match '\{'
}

Invoke-Section 'config' {
    $null = Invoke-Cli 'config' 'config list'
    $null = Invoke-Cli 'config' 'config list --json' -Match '\{'
    $null = Invoke-Cli 'config' 'config set lan.enabled true'
    $null = Invoke-Cli 'config' 'config get lan.enabled' -Match 'true'
    $null = Invoke-Cli 'config' "config export $work\settings.json"
    $null = Invoke-Cli 'config' 'config reset'
    $null = Invoke-Cli 'config' 'config get lan.enabled' -Match 'false'
    $null = Invoke-Cli 'config' "config import $work\settings.json"
    $null = Invoke-Cli 'config' 'config get lan.enabled' -Match 'true'
    $null = Invoke-Cli 'config' 'config reset'
}

Invoke-Section 'unattend' {
    $null = Invoke-Cli 'unattend' 'unattend presets --json' -Match 'corporate'
    foreach ($preset in 'default', 'clean', 'corporate', 'vm') {
        $null = Invoke-Cli 'unattend' "unattend generate --preset $preset --out $work\unattend\$preset.xml"
        Test-Effect 'unattend' "$preset.xml é XML válido" { [xml](Get-Content "$work\unattend\$preset.xml" -Raw -Encoding UTF8) }
        $null = Invoke-Cli 'unattend' "unattend validate $work\unattend\$preset.xml"
    }
    $null = Invoke-Cli 'unattend' "unattend generate --preset vm --out $work\unattend\pasta --not-autounattend"
    Test-Effect 'unattend' 'notautounattend.xml gerado' { Test-Path "$work\unattend\pasta\notautounattend.xml" }
    Set-Content "$work\unattend\ruim.xml" '<unattend><quebrado>'
    $null = Invoke-Cli 'unattend' "unattend validate $work\unattend\ruim.xml" -Expected 2
    $null = Invoke-Cli 'unattend' "unattend generate --preset nada --out $work\unattend\x.xml" -Expected 2
}

Invoke-Section 'perfil' {
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object System.Drawing.Bitmap 320, 200
    $g = [System.Drawing.Graphics]::FromImage($bmp); $g.Clear([System.Drawing.Color]::Teal); $g.Dispose()
    $bmp.Save("$work\fundo.png", [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()

    Set-Json "$work\profile.json" @{
        schemaVersion        = 1
        metadata             = @{ name = 'Teste no Sandbox' }
        theme                = @{ appsMode = 'Dark'; systemMode = 'Dark'; accentColorHex = '#107C10'; enableTransparency = $false }
        taskbar              = @{ alignment = 'Left'; search = 'Hidden'; showTaskView = $false; showWidgets = $false; showClockSeconds = $true; autoHide = $false }
        wallpaper            = @{ mode = 'Single'; fit = 'Fill'; items = @(@{ relativePath = 'fundo.png' }); lockChanges = $true }
        explorer             = @{ showFileExtensions = $true; showHiddenFiles = $true; openExplorerToThisPc = $true; powerPlan = 'HighPerformance' }
        system               = @{ dnsPreset = 'Cloudflare'; enableLongPaths = $true; powerShellExecutionPolicy = 'RemoteSigned' }
        terminalProfile      = @{ fontSize = 12 }
        environmentVariables = @(
            @{ name = 'WP_TESTE_USER'; value = 'usuario'; scope = 'User' },
            @{ name = 'WP_TESTE_MACHINE'; value = 'maquina'; scope = 'Machine' })
        fileAssociations     = @(@{ extension = '.wpteste'; progId = 'txtfile'; applicationName = 'Bloco de Notas' })
        packages             = @()
    }
    Set-Json "$work\profile-ruim.json" @{ schemaVersion = 9; campoErrado = 1 }

    $null = Invoke-Cli 'perfil' "profile validate $work\profile.json"
    $null = Invoke-Cli 'perfil' "profile validate $work\profile-ruim.json" -Expected 2
    $null = Invoke-Cli 'perfil' "apply $work\nao-existe.json" -Expected 2
    $null = Invoke-Cli 'perfil' 'apply https://example.com/p.json' -Expected 2
    $null = Invoke-Cli 'perfil' "apply $work\profile.json --dry-run" -Match 'dry-run'
    Test-Effect 'perfil' 'dry-run não alterou o sistema' { -not [Environment]::GetEnvironmentVariable('WP_TESTE_USER', 'User') }

    # O Terminal e alguns adaptadores não existem no Sandbox: uma etapa pode falhar (exit 1) sem invalidar as demais.
    $null = Invoke-Cli 'perfil' "apply $work\profile.json --json" -Expected 0, 1 -TimeoutSec 600

    $hkcu = 'HKCU:\Software\Microsoft\Windows\CurrentVersion'
    Test-Effect 'efeito' 'tema escuro nos apps' { (Get-Reg "$hkcu\Themes\Personalize" 'AppsUseLightTheme') -eq 0 }
    Test-Effect 'efeito' 'tema escuro no sistema' { (Get-Reg "$hkcu\Themes\Personalize" 'SystemUsesLightTheme') -eq 0 }
    Test-Effect 'efeito' 'transparência desligada' { (Get-Reg "$hkcu\Themes\Personalize" 'EnableTransparency') -eq 0 }
    Test-Effect 'efeito' 'barra alinhada à esquerda' { (Get-Reg "$hkcu\Explorer\Advanced" 'TaskbarAl') -eq 0 }
    Test-Effect 'efeito' 'busca oculta' { (Get-Reg "$hkcu\Search" 'SearchboxTaskbarMode') -eq 0 }
    Test-Effect 'efeito' 'extensões visíveis' { (Get-Reg "$hkcu\Explorer\Advanced" 'HideFileExt') -eq 0 }
    Test-Effect 'efeito' 'arquivos ocultos visíveis' { (Get-Reg "$hkcu\Explorer\Advanced" 'Hidden') -eq 1 }
    Test-Effect 'efeito' 'Explorer abre em Este Computador' { (Get-Reg "$hkcu\Explorer\Advanced" 'LaunchTo') -eq 1 }
    Test-Effect 'efeito' 'papel de parede trocado' { (Get-Reg 'HKCU:\Control Panel\Desktop' 'WallPaper') -match 'fundo' }
    Test-Effect 'efeito' 'troca de papel de parede bloqueada' { (Get-Reg "$hkcu\Policies\ActiveDesktop" 'NoChangingWallPaper') -eq 1 }
    Test-Effect 'efeito' 'caminhos longos' { (Get-Reg 'HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem' 'LongPathsEnabled') -eq 1 }
    Test-Effect 'efeito' 'DNS Cloudflare' { (Get-DnsClientServerAddress -AddressFamily IPv4).ServerAddresses -contains '1.1.1.1' }
    Test-Effect 'efeito' 'ExecutionPolicy RemoteSigned' { (Get-ExecutionPolicy -Scope CurrentUser) -eq 'RemoteSigned' }
    Test-Effect 'efeito' 'variável de usuário' { [Environment]::GetEnvironmentVariable('WP_TESTE_USER', 'User') -eq 'usuario' }
    Test-Effect 'efeito' 'variável de máquina' { [Environment]::GetEnvironmentVariable('WP_TESTE_MACHINE', 'Machine') -eq 'maquina' }
    Test-Effect 'efeito' 'associação .wpteste importada' { (& dism.exe /Online /Get-DefaultAppAssociations | Out-String) -match '\.wpteste' }

    $null = Invoke-Cli 'perfil' "apply $work\profile.json --json" -Expected 0, 1 -TimeoutSec 600

    # Receita no formato antigo, por fase.
    Set-Json "$work\receita.json" @{
        schemaVersion = 1
        tweaks        = @(
            @{ id = 'maquina'; scope = 'Machine'; subKey = 'SOFTWARE\WinProvisionTeste'; valueName = 'Fase'; value = 7 },
            @{ id = 'usuario'; scope = 'User'; subKey = 'Software\WinProvisionTeste'; valueName = 'Fase'; value = 8 })
        packages      = @()
    }
    foreach ($phase in 'setup-complete', 'first-logon', 'interactive') {
        $null = Invoke-Cli 'fases' "apply $work\receita.json --phase $phase --json" -TimeoutSec 600
    }
    Test-Effect 'efeito' 'tweak de máquina aplicado' { (Get-Reg 'HKLM:\SOFTWARE\WinProvisionTeste' 'Fase') -eq 7 }
    Test-Effect 'efeito' 'tweak de usuário aplicado' { (Get-Reg 'HKCU:\Software\WinProvisionTeste' 'Fase') -eq 8 }
}

Invoke-Section 'agendamento' {
    $null = Invoke-Cli 'agenda' 'schedule list' -Match 'CheckUpdates'
    foreach ($task in 'CheckUpdates', 'AutoUpdatePackages', 'SelfUpdate', 'CloudBackup', 'CleanupCache', 'LocalBackup') {
        $null = Invoke-Cli 'agenda' "schedule enable $task --interval 24"
        Test-Effect 'agenda' "tarefa $task criada" { Get-ScheduledTask -TaskPath '\WinProvision\' -TaskName $task }
    }
    $null = Invoke-Cli 'agenda' 'schedule status --json' -Match '\{'
    $null = Invoke-Cli 'agenda' 'schedule run CleanupCache' -TimeoutSec 300
    $null = Invoke-Cli 'agenda' 'schedule disable CheckUpdates'
}

Invoke-Section 'backup-logs' {
    $null = Invoke-Cli 'backup' 'backup local push' -TimeoutSec 300
    $null = Invoke-Cli 'backup' 'backup local list'
    $null = Invoke-Cli 'backup' 'backup local status'
    $null = Invoke-Cli 'backup' 'backup gist status' -Expected 0, 1
    $null = Invoke-Cli 'logs' 'logs list'
    $null = Invoke-Cli 'logs' 'logs tail --lines 20'
    $null = Invoke-Cli 'logs' "logs export $work\logs.zip"
    Test-Effect 'logs' 'zip dos logs criado' { Test-Path "$work\logs.zip" }
    Copy-Item "$work\logs.zip" $out -ErrorAction SilentlyContinue
}

Invoke-Section 'lan' {
    $null = Invoke-Cli 'lan' 'lan peers' -TimeoutSec 60
    [System.IO.File]::WriteAllText("$work\envio.txt", ('lan ' * 1000))
    [System.IO.File]::WriteAllText("$work\lan\servido.txt", ('pull ' * 1000))
    $server = Start-Process $cli -ArgumentList "lan serve --dir $work\lan --port 53317 --pin 1234" -PassThru `
        -RedirectStandardOutput "$out\lan-serve.log" -RedirectStandardError "$out\lan-serve.err.log" -WindowStyle Hidden
    try {
        Start-Sleep 5
        $null = Invoke-Cli 'lan' "lan send $work\envio.txt --to 127.0.0.1:53317 --pin 1234"
        Test-Effect 'lan' 'arquivo recebido' { Get-ChildItem "$work\lan" -Recurse -Filter envio.txt }
        $null = Invoke-Cli 'lan' "lan pull servido.txt --from 127.0.0.1:53317 --out $work\lanout --pin 1234"
        Test-Effect 'lan' 'arquivo baixado' { Get-ChildItem "$work\lanout" -Recurse -Filter servido.txt }
        $null = Invoke-Cli 'lan' "lan send $work\envio.txt --to 127.0.0.1:53317 --pin 9999" -Expected 1, 5
    }
    finally { if (-not $server.HasExited) { $server.Kill() } }
}

Invoke-Section 'office-selfupdate' {
    $null = Invoke-Cli 'office' "office export-xml --product O365ProPlusRetail --lang pt-br --exclude Access,Publisher --out $work\office.xml"
    Test-Effect 'office' 'office.xml é XML válido' { [xml](Get-Content "$work\office.xml" -Raw) }
    $null = Invoke-Cli 'office' 'office odt status' -Expected 0, 1
    $null = Invoke-Cli 'self-update' 'self-update --check' -Expected 0, 1
}

Invoke-Section 'motores' {
    $null = Invoke-Cli 'motores' 'bootstrap tools' -TimeoutSec 600
    $null = Invoke-Cli 'winget' 'bootstrap winget' -TimeoutSec 900
    $null = Invoke-Cli 'winget' 'source list --provider winget' -Match 'winget'
    $null = Invoke-Cli 'winget' 'search jq --source winget --limit 5' -Match 'jqlang' -TimeoutSec 300
    $null = Invoke-Cli 'winget' 'show jqlang.jq --source winget' -Match 'jq' -TimeoutSec 300
    $null = Invoke-Cli 'winget' 'show jqlang.jq --source winget --versions' -TimeoutSec 300
    $null = Invoke-Cli 'winget' 'install jqlang.jq --source winget --silent --scope machine' -TimeoutSec 600
    $null = Invoke-Cli 'winget' 'list --source winget --query jq' -Match 'jq' -TimeoutSec 300
    $null = Invoke-Cli 'winget' 'updates --source winget' -TimeoutSec 300
    $null = Invoke-Cli 'winget' 'upgrade jqlang.jq --source winget --silent' -TimeoutSec 600
    $null = Invoke-Cli 'winget' "export $work\pacotes.json --source winget" -TimeoutSec 300
    Test-Effect 'winget' 'exportação gravada' { (Get-Content "$work\pacotes.json" -Raw) -match 'jq' }
    $null = Invoke-Cli 'winget' 'uninstall jqlang.jq --source winget --silent' -TimeoutSec 600
    $null = Invoke-Cli 'winget' "import $work\pacotes.json --ignore-unavailable" -TimeoutSec 900

    $null = Invoke-Cli 'choco' 'bootstrap choco' -TimeoutSec 900
    $null = Invoke-Cli 'choco' 'search 7zip --source choco --limit 5' -Match '7zip' -TimeoutSec 300
    $null = Invoke-Cli 'choco' 'install 7zip.portable --source choco --silent' -TimeoutSec 600
    $null = Invoke-Cli 'choco' 'list --source choco' -Match '7zip' -TimeoutSec 300
    $null = Invoke-Cli 'choco' 'uninstall 7zip.portable --source choco --silent' -TimeoutSec 600

    $null = Invoke-Cli 'powershell' 'search PSScriptAnalyzer --source winps --limit 3' -Expected 0, 1 -TimeoutSec 600
    $null = Invoke-Cli 'msstore' 'search terminal --source msstore --limit 3' -Expected 0, 1 -TimeoutSec 600

    Set-Json "$work\profile-pacotes.json" @{
        schemaVersion = 1
        packages      = @(@{ provider = 'winget'; id = 'jqlang.jq' }, @{ provider = 'choco'; id = '7zip.portable' })
    }
    $null = Invoke-Cli 'perfil' "apply $work\profile-pacotes.json --json" -TimeoutSec 900
    $null = Invoke-Cli 'perfil' 'list --source all' -Match '7zip' -TimeoutSec 600

    $null = Invoke-Cli 'office' 'office odt install' -TimeoutSec 600
}

Invoke-Section 'desinstalacao' {
    $p = Start-Process msiexec.exe -ArgumentList "/x `"$($msi.FullName)`" /qn /norestart /l*v `"$out\uninstall.log`"" -PassThru -Wait
    Add-Check 'desinstalacao' 'msiexec /x' ($p.ExitCode -eq 0) "exit $($p.ExitCode)"
    Test-Effect 'desinstalacao' 'tarefas agendadas removidas' { -not (Get-ScheduledTask -TaskPath '\WinProvision\' -ErrorAction SilentlyContinue) }
    Test-Effect 'desinstalacao' 'pasta removida' { -not (Test-Path $installDir) }
}

$failed = @($checks | Where-Object { -not $_.passed }).Count
Set-Json (Join-Path $out 'result.json') @{ success = ($failed -eq 0); total = $checks.Count; failed = $failed; checks = @($checks) }
Write-Host "`nFim: $($checks.Count) verificações, $failed falha(s). Resultado em $out"
