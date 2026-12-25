<#
.SYNOPSIS
    Gera o MSI e o instalador WiX Burn com interface Avalonia (WinProvision.Store-<versão>-x64-Setup.exe) em installer/artifacts.
.EXAMPLE
    pwsh -File installer/build-bundle.ps1 -Version 2.0.0
#>
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')] [string] $Version = '2.0.0',
    [string] $CertificateThumbprint,
    # Reaproveita um MSI já gerado em installer/artifacts (útil para iterar rápido na UI do instalador).
    [switch] $SkipMsiBuild
)

$ErrorActionPreference = 'Stop'
$artifacts = Join-Path $PSScriptRoot 'artifacts'
$setupUiDir = Join-Path $artifacts 'setup-ui\win-x64'
$msiPath = Join-Path $artifacts "WinProvision.Store-$Version-x64.msi"

if (-not $SkipMsiBuild) {
    $msiArgs = @{ Version = $Version }
    if ($CertificateThumbprint) { $msiArgs.CertificateThumbprint = $CertificateThumbprint }
    & (Join-Path $PSScriptRoot 'build-msi.ps1') @msiArgs
}

if (-not (Test-Path $msiPath)) {
    throw "MSI não encontrado em $msiPath. Execute sem -SkipMsiBuild."
}

if (Test-Path $setupUiDir) {
    Remove-Item $setupUiDir -Recurse -Force
}

dotnet publish (Join-Path $PSScriptRoot 'WinProvision.Setup.Ui\WinProvision.Setup.Ui.csproj') -c Release -r win-x64 --self-contained -p:Version=$Version -o $setupUiDir
if ($LASTEXITCODE) { throw 'Falha ao publicar a interface do instalador.' }

$setupExe = Join-Path $setupUiDir 'WinProvision.Setup.Ui.exe'
if (-not (Test-Path $setupExe)) { throw 'O publish não gerou WinProvision.Setup.Ui.exe.' }

# Assinatura: a interface antes de entrar no bundle; o bundle é assinado pelo próprio build do WiX.
$signArgs = @()
if ($CertificateThumbprint) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object FullName | Select-Object -Last 1
    if (-not $signtool) { throw 'signtool.exe não encontrado (instale o Windows SDK).' }
    $timestamp = 'http://timestamp.digicert.com'
    $uiBinaries = Get-ChildItem $setupUiDir -Filter 'WinProvision.Setup.Ui.*' | Where-Object { $_.Extension -in '.exe', '.dll' }
    & $signtool.FullName sign /sha1 $CertificateThumbprint /d 'WinProvision Store Setup' /fd SHA256 /tr $timestamp /td SHA256 $uiBinaries.FullName
    if ($LASTEXITCODE) { throw 'Falha ao assinar a interface do instalador.' }
    $signArgs = '-p:SignOutput=true', "-p:SignToolPath=$($signtool.FullName)", "-p:CertificateThumbprint=$CertificateThumbprint", "-p:TimestampUrl=$timestamp"
}

# WiX 5 PayloadGroup não aceita <Files> diretamente; gera o manifesto de payloads em artifacts/.
$payloadsFile = Join-Path $artifacts 'SetupUiPayloads.g.wxs'
$setupUiRoot = (Resolve-Path $setupUiDir).Path.TrimEnd('\') + '\'
$payloadLines = New-Object 'System.Collections.Generic.List[string]'
$payloadLines.Add('<?xml version="1.0" encoding="utf-8"?>')
$payloadLines.Add('<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">')
$payloadLines.Add('  <Fragment>')
$payloadLines.Add('    <PayloadGroup Id="SetupUiPayloads">')
$index = 0
Get-ChildItem -Path $setupUiDir -Recurse -File | Where-Object {
    $_.Extension -ne '.pdb' -and -not $_.FullName.Equals($setupExe, [StringComparison]::OrdinalIgnoreCase)
} | Sort-Object FullName | ForEach-Object {
    $index++
    $relative = $_.FullName.Substring($setupUiRoot.Length)
    $escapedSource = [System.Security.SecurityElement]::Escape($_.FullName)
    $escapedName = [System.Security.SecurityElement]::Escape($relative)
    $payloadLines.Add("      <Payload Id=""SetupUi_$index"" Name=""$escapedName"" SourceFile=""$escapedSource"" />")
}
$payloadLines.Add('    </PayloadGroup>')
$payloadLines.Add('  </Fragment>')
$payloadLines.Add('</Wix>')
[System.IO.File]::WriteAllLines($payloadsFile, $payloadLines, [System.Text.UTF8Encoding]::new($false))

dotnet build (Join-Path $PSScriptRoot 'WinProvision.Bundle\WinProvision.Bundle.wixproj') -c Release -t:Rebuild -p:ProductVersion=$Version -p:SetupUiDir=$setupUiDir -p:MsiPath=$msiPath -p:SetupUiPayloadsFile=$payloadsFile @signArgs -o $artifacts
if ($LASTEXITCODE) { throw 'Falha ao gerar o bundle WiX Burn.' }

$bundlePath = Join-Path $artifacts "WinProvision.Store-$Version-x64-Setup.exe"
if (-not (Test-Path $bundlePath)) { throw "O bundle não foi encontrado em $bundlePath." }

$hash = (Get-FileHash $bundlePath -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content "$bundlePath.sha256" "$hash  $(Split-Path -Leaf $bundlePath)" -Encoding ascii

# Teste do Setup.exe no Windows Sandbox, com o caminho real desta máquina.
(Get-Content (Join-Path $PSScriptRoot 'sandbox\WinProvision.SetupTest.wsb') -Raw).
    Replace('C:\CaminhoDoRepo\installer', [System.Security.SecurityElement]::Escape($PSScriptRoot)) |
    Set-Content (Join-Path $artifacts 'WinProvision.SetupTest.wsb') -Encoding utf8
New-Item -ItemType Directory -Force (Join-Path $artifacts 'wsb-results') | Out-Null

Write-Host "Setup (Burn):    $bundlePath"
Write-Host "SHA-256:         $hash"
Write-Host "Tamanho:         $([Math]::Round((Get-Item $bundlePath).Length / 1MB, 1)) MB"
