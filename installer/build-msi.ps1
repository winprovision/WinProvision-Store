<#
.SYNOPSIS
    Publica GUI e CLI (NativeAOT, win-x64) e gera o MSI e o .sha256 em installer/artifacts.
.EXAMPLE
    pwsh -File installer/build-msi.ps1 -Version 2.0.0
#>
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')] [string] $Version = '2.0.0',
    # Certificado de assinatura de código (no repositório do usuário). Sem ele o MSI sai sem assinatura.
    [string] $CertificateThumbprint
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$artifacts = Join-Path $PSScriptRoot 'artifacts'
$publish = Join-Path $artifacts 'publish\win-x64'

# O compilador NativeAOT procura o vswhere no PATH.
$env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"

# wsb-results fica: guarda o resultado dos testes e o Sandbox pode mantê-la presa depois de fechado.
if (Test-Path $artifacts) { Get-ChildItem $artifacts -Exclude 'wsb-results' | Remove-Item -Recurse -Force }

# O publish da GUI também publica a CLI e o winpe-agent na mesma pasta (alvos WinProvisionPublishCliBesideGui / WinProvisionPublishPeAgentBesideCli).
dotnet publish (Join-Path $root 'src\Apps\WinProvision.Gui\WinProvision.Gui.csproj') -c Release -r win-x64 -p:Platform=x64 --self-contained -p:Version=$Version -o $publish
if ($LASTEXITCODE) { throw 'Falha ao publicar o aplicativo.' }
foreach ($exe in 'WinProvision.Gui.exe', 'winprovision.exe', 'winpe-agent.exe') {
    if (-not (Test-Path (Join-Path $publish $exe))) { throw "O publish não gerou $exe." }
}
if (-not (Test-Path (Join-Path $publish 'Tools\aria2\win-x64\aria2c.exe'))) {
    throw 'O publish não incluiu Tools\aria2\win-x64\aria2c.exe.'
}

# Rebuild obrigatório: o build incremental não vê mudanças nos arquivos colhidos e reaproveitaria o MSI anterior.
dotnet build (Join-Path $PSScriptRoot 'WinProvision.Installer\WinProvision.Installer.wixproj') -c Release -t:Rebuild -p:ProductVersion=$Version -p:AppPublishDir=$publish -o $artifacts
if ($LASTEXITCODE) { throw 'Falha ao gerar o instalador.' }

$msi = Get-ChildItem $artifacts -Recurse -Filter "WinProvision.Store-$Version-x64.msi" | Select-Object -First 1
if (-not $msi) { throw 'O MSI não foi encontrado após o build.' }
# O WiX grava em uma subpasta por cultura; o MSI fica na raiz de artifacts.
$msi = Move-Item $msi.FullName $artifacts -Force -PassThru

# A descrição da assinatura é o nome que o UAC mostra ao abrir o MSI. Assinar antes de calcular o SHA-256.
if ($CertificateThumbprint) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object FullName | Select-Object -Last 1
    if (-not $signtool) { throw 'signtool.exe não encontrado (instale o Windows SDK).' }
    & $signtool.FullName sign /sha1 $CertificateThumbprint /d 'WinProvision Store' /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $msi.FullName
    if ($LASTEXITCODE) { throw 'Falha ao assinar o instalador.' }
}

$hash = (Get-FileHash $msi.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content "$($msi.FullName).sha256" "$hash  $($msi.Name)" -Encoding ascii

# O Windows Sandbox exige caminho absoluto: gera uma cópia do .wsb apontando para a pasta deste MSI.
$wsb = Join-Path $artifacts 'WinProvision.wsb'
$folder = [System.Security.SecurityElement]::Escape($msi.DirectoryName)
(Get-Content (Join-Path $PSScriptRoot 'sandbox\WinProvision.wsb') -Raw).Replace('C:\WinProvisionMsi', $folder) |
    Set-Content $wsb -Encoding utf8

# Mesmo processo para o smoke test automático. A pasta de resultados precisa existir antes de abrir o Sandbox.
New-Item -ItemType Directory -Force (Join-Path $artifacts 'wsb-results') | Out-Null
foreach ($name in 'WinProvision.SmokeTest.wsb', 'WinProvision.CliTest.wsb') {
    (Get-Content (Join-Path $PSScriptRoot "sandbox\$name") -Raw).
        Replace('C:\CaminhoDoRepo\installer', [System.Security.SecurityElement]::Escape($PSScriptRoot)) |
        Set-Content (Join-Path $artifacts $name) -Encoding utf8
}

Write-Host "Instalador:      $($msi.FullName)"
Write-Host "SHA-256:         $hash"
Write-Host "Windows Sandbox: $wsb"
Write-Host "Testes no WSB:   $artifacts\WinProvision.SmokeTest.wsb e WinProvision.CliTest.wsb"
