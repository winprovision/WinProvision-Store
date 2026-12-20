<#
.SYNOPSIS
    Smoke test do MSI dentro do Windows Sandbox: instala, verifica, desinstala e grava o resultado.
.DESCRIPTION
    Disparado pelo LogonCommand de WinProvision.SmokeTest.wsb. Recusa rodar fora do Sandbox.
    Compatível com o Windows PowerShell 5.1 (o único presente no Sandbox).
#>
[CmdletBinding()]
param(
    [string] $MsiDir = 'C:\WinProvisionMsi',
    [string] $ResultsDir = 'C:\SmokeResults'
)

$ErrorActionPreference = 'Stop'

# Proteção: este script instala e desinstala software. Só roda na conta do Windows Sandbox.
if ($env:USERNAME -ne 'WDAGUtilityAccount') {
    Write-Error 'Este teste só pode ser executado dentro do Windows Sandbox.'
    exit 2
}

$installDir = Join-Path $env:ProgramFiles 'WinProvision Store'
$shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\WinProvision Store.lnk'
$envKey = 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
$checks = New-Object System.Collections.ArrayList
$started = Get-Date
$msiName = $null

Remove-Item (Join-Path $ResultsDir 'result.json'), (Join-Path $ResultsDir 'summary.txt') -Force -ErrorAction SilentlyContinue

function Add-Check([string] $Name, [bool] $Passed, [string] $Detail = '') {
    [void] $checks.Add([pscustomobject]@{ name = $Name; passed = $Passed; detail = $Detail })
    $tag = if ($Passed) { 'OK   ' } else { 'FALHA' }
    Write-Host "[$tag] $Name $Detail"
}

function Get-MachinePathEntries {
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($envKey)
    try { $raw = [string] $key.GetValue('Path', '', 'DoNotExpandEnvironmentNames') } finally { $key.Dispose() }
    @($raw -split ';' | Where-Object { $_ })
}

function Test-InstallDirInPath {
    @(Get-MachinePathEntries | Where-Object { $_.TrimEnd('\') -eq $installDir }).Count
}

function Invoke-Msi([string] $Action, [string] $Msi, [string] $Log) {
    $arguments = "$Action `"$Msi`" /qn /norestart /l*v `"$(Join-Path $ResultsDir $Log)`""
    $p = Start-Process msiexec.exe -ArgumentList $arguments -PassThru
    $null = $p.Handle   # sem isto o PowerShell 5.1 pode devolver ExitCode nulo
    if (-not $p.WaitForExit(600000)) { $p.Kill(); throw "msiexec $Action passou de 10 minutos." }
    $p.ExitCode
}

# Executa 'winprovision' pelo nome, resolvido pelo PATH, como faria um terminal novo.
function Test-Cli([string] $Arguments, [string] $Expected) {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = "$env:SystemRoot\System32\cmd.exe"
    $info.Arguments = "/d /c winprovision $Arguments"
    $info.WorkingDirectory = $env:TEMP
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $p = [System.Diagnostics.Process]::Start($info)
    $out = $p.StandardOutput.ReadToEndAsync()
    $err = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit(60000)) {
        & taskkill.exe /T /F /PID $p.Id | Out-Null
        Add-Check "winprovision $Arguments" $false 'sem resposta em 60 s'
        return
    }
    $text = ($out.Result + $err.Result).Trim()
    Set-Content (Join-Path $ResultsDir "cli-$($Arguments -replace '[^a-z]+', '-').log".Replace('--', '-')) $text -Encoding UTF8
    $passed = $p.ExitCode -eq 0 -and $text.Length -gt 0 -and $text -match $Expected
    $firstLine = @($text -split "`r?`n")[0]
    Add-Check "winprovision $Arguments" $passed "(exit $($p.ExitCode)) $firstLine"
}

try {
    $msi = Get-ChildItem $MsiDir -Filter 'WinProvision.Store-*-x64.msi' |
        Sort-Object LastWriteTime | Select-Object -Last 1
    if (-not $msi) { throw "Nenhum MSI em $MsiDir." }
    $msiName = $msi.Name
    $version = [regex]::Match($msiName, '\d+\.\d+\.\d+').Value

    $shaFile = "$($msi.FullName).sha256"
    if (Test-Path $shaFile) {
        $expected = ((Get-Content $shaFile -Raw).Trim() -split '\s+')[0]
        Add-Check 'SHA-256 do MSI' ((Get-FileHash $msi.FullName -Algorithm SHA256).Hash -eq $expected)
    }

    Add-Check 'PATH sem a pasta antes de instalar' ((Test-InstallDirInPath) -eq 0)

    # Instalação
    $code = Invoke-Msi '/i' $msi.FullName 'install.log'
    Add-Check 'Instalação (msiexec /i)' ($code -eq 0 -or $code -eq 3010) "exit $code"
    if ($code -ne 0 -and $code -ne 3010) { throw 'A instalação falhou; veja install.log.' }

    $count = Test-InstallDirInPath
    Add-Check 'PATH da máquina contém a pasta uma vez' ($count -eq 1) "ocorrências: $count"

    foreach ($file in 'WinProvision.Gui.exe', 'winprovision.exe') {
        Add-Check "Binário $file" (Test-Path (Join-Path $installDir $file))
    }

    # Quando o publish está ao lado do MSI, confere todos os arquivos que o MSI deveria levar.
    $publish = Join-Path $MsiDir 'publish\win-x64'
    if (Test-Path $publish) {
        $files = @(Get-ChildItem $publish -Recurse -File | Where-Object { $_.Extension -ne '.pdb' })
        $missing = @($files | ForEach-Object { $_.FullName.Substring($publish.Length + 1) } |
            Where-Object { -not (Test-Path -LiteralPath (Join-Path $installDir $_)) })
        Add-Check 'Todos os arquivos do publish instalados' ($missing.Count -eq 0) `
            "$($files.Count) esperados, $($missing.Count) ausentes $(($missing | Select-Object -First 5) -join ', ')"
    }

    Add-Check 'Atalho no Menu Iniciar' (Test-Path $shortcut) $shortcut

    # PATH como um terminal aberto depois da instalação o enxergaria.
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' +
        [Environment]::GetEnvironmentVariable('Path', 'User')
    Test-Cli '--version' ([regex]::Escape($version))
    Test-Cli '--help' 'winprovision'
    Test-Cli 'unattend presets' '\S'

    # Desinstalação
    $code = Invoke-Msi '/x' $msi.FullName 'uninstall.log'
    Add-Check 'Desinstalação (msiexec /x)' ($code -eq 0 -or $code -eq 3010) "exit $code"

    $count = Test-InstallDirInPath
    Add-Check 'PATH limpo após desinstalar' ($count -eq 0) "ocorrências: $count"

    $left = @()
    if (Test-Path $installDir) { $left = @(Get-ChildItem $installDir -Recurse -Force -File) }
    Add-Check 'Arquivos removidos' (-not (Test-Path $installDir)) `
        "$($left.Count) restantes $(($left | Select-Object -First 5 -ExpandProperty Name) -join ', ')"
    Add-Check 'Atalho removido' (-not (Test-Path $shortcut))
    Add-Check 'Registro do instalador removido' `
        (-not (Get-ItemProperty 'HKLM:\Software\WinProvision\Installer' -Name CliPath -ErrorAction SilentlyContinue))
}
catch {
    Add-Check 'Execução do teste' $false $_.Exception.Message
}
finally {
    $failed = @($checks | Where-Object { -not $_.passed }).Count
    $success = $checks.Count -gt 0 -and $failed -eq 0
    $status = if ($success) { 'PASSOU' } else { 'FALHOU' }

    $summary = @(
        "Smoke test do MSI: $status"
        "MSI: $msiName"
        "Verificações: $($checks.Count), falhas: $failed"
        ''
    ) + @($checks | ForEach-Object {
        $tag = if ($_.passed) { 'OK   ' } else { 'FALHA' }
        "[$tag] $($_.name) $($_.detail)".TrimEnd()
    })
    Set-Content (Join-Path $ResultsDir 'summary.txt') $summary -Encoding UTF8

    # result.json por último: a existência dele indica que o teste terminou.
    [pscustomobject]@{
        success    = $success
        msi        = $msiName
        startedAt  = $started.ToString('o')
        finishedAt = (Get-Date).ToString('o')
        failed     = $failed
        checks     = @($checks)
    } | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $ResultsDir 'result.json') -Encoding UTF8

    Write-Host "`n$status ($failed falha(s)). Resultado em $ResultsDir"
}

if (-not $success) { exit 1 }
