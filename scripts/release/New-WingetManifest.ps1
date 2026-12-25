<#
.SYNOPSIS
    Gera, valida e opcionalmente submete os manifestos WinGet (schema 1.12.0) do WinProvision Store.

.DESCRIPTION
    Cria os três arquivos YAML em <OutDir>\WinProvision.Store\<Version>\ em UTF-8 sem BOM,
    compatível com Windows PowerShell 5.1 e PowerShell 7+.

.EXAMPLE
    .\scripts\release\New-WingetManifest.ps1 -Version 2.0.0 -InstallerPath artifacts\release\WinProvision.Store-2.0.0-x64.msi -SkipValidate
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string] $Version,

    [Parameter(Mandatory)]
    [string] $InstallerPath,

    [string] $OutDir = 'artifacts\winget',

    [switch] $SkipValidate,

    [switch] $Submit
)

$ErrorActionPreference = 'Stop'

function Get-MsiProductCode {
    param([Parameter(Mandatory)] [string] $MsiPath)

    $installer = $null
    $database = $null
    $view = $null
    $record = $null
    try {
        $installer = New-Object -ComObject WindowsInstaller.Installer
        $database = $installer.GetType().InvokeMember(
            'OpenDatabase',
            [System.Reflection.BindingFlags]::InvokeMethod,
            $null,
            $installer,
            @($MsiPath, 0)
        )
        $view = $database.GetType().InvokeMember(
            'OpenView',
            [System.Reflection.BindingFlags]::InvokeMethod,
            $null,
            $database,
            @("SELECT Value FROM Property WHERE Property = 'ProductCode'")
        )
        $null = $view.GetType().InvokeMember('Execute', [System.Reflection.BindingFlags]::InvokeMethod, $null, $view, $null)
        $record = $view.GetType().InvokeMember('Fetch', [System.Reflection.BindingFlags]::InvokeMethod, $null, $view, $null)
        if ($null -ne $record) {
            $value = [string]$record.GetType().InvokeMember('StringData', [System.Reflection.BindingFlags]::GetProperty, $null, $record, @(1))
            if (-not [string]::IsNullOrWhiteSpace($value)) {
                $trimmed = $value.Trim()
                if ($trimmed -match '^\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$') {
                    return $trimmed.ToUpperInvariant()
                }
            }
        }
    } catch {
        # Em arquivos de teste ou ambientes sem Windows Installer COM, omite ProductCode.
    } finally {
        foreach ($comObj in @($record, $view, $database, $installer)) {
            if ($null -ne $comObj -and [System.Runtime.InteropServices.Marshal]::IsComObject($comObj)) {
                $null = [System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($comObj)
            }
        }
    }

    return $null
}

$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$packageId = 'WinProvision.Store'
$repoUrl = 'https://github.com/winprovision/WinProvision-Store'
$upgradeCode = '{8E1B7C52-3A4F-4D9E-9B61-2F7A5C0D4E13}'
$installerUrl = "$repoUrl/releases/download/v$Version/WinProvision.Store-$Version-x64.msi"
$wingetCreateUrl = 'https://github.com/microsoft/winget-create/releases/download/v1.12.13.0/wingetcreate.exe'
$wingetCreateSha256 = '24042bd37915805615e6cf969ac57c6439124c3fe85823327f5f3fb24bd9ffea'

if (-not (Test-Path -LiteralPath $InstallerPath -PathType Leaf)) {
    throw "Instalador não encontrado: $InstallerPath"
}
$resolvedInstallerPath = (Resolve-Path -LiteralPath $InstallerPath).Path
$installerHash = (Get-FileHash -LiteralPath $resolvedInstallerPath -Algorithm SHA256).Hash.ToLowerInvariant()
$productCode = Get-MsiProductCode -MsiPath $resolvedInstallerPath

$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
if ([System.IO.Path]::IsPathRooted($OutDir)) {
    $outDirPath = $OutDir
} else {
    $outDirPath = Join-Path $repoRoot $OutDir
}

$targetDir = Join-Path (Join-Path $outDirPath $packageId) $Version
if (-not (Test-Path -LiteralPath $targetDir -PathType Container)) {
    New-Item -ItemType Directory -Force -Path $targetDir | Out-Null
}
$targetDir = (Resolve-Path -LiteralPath $targetDir).Path

$versionYaml = @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.1.12.0.schema.json
PackageIdentifier: $packageId
PackageVersion: $Version
DefaultLocale: pt-BR
ManifestType: version
ManifestVersion: 1.12.0
"@ -replace "`r`n", "`n"
$versionYaml = $versionYaml.TrimEnd("`n") + "`n"

$productCodeLine = ''
if (-not [string]::IsNullOrWhiteSpace($productCode)) {
    $productCodeLine = "`n    ProductCode: '$productCode'"
}

$installerYaml = @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.1.12.0.schema.json
PackageIdentifier: $packageId
PackageVersion: $Version
InstallerLocale: pt-BR
MinimumOSVersion: 10.0.17763.0
InstallerType: wix
Scope: machine
UpgradeBehavior: install
AppsAndFeaturesEntries:
  - DisplayName: WinProvision Store
    Publisher: WinProvision
    DisplayVersion: $Version
    UpgradeCode: '$upgradeCode'$productCodeLine
Installers:
  - Architecture: x64
    InstallerUrl: $installerUrl
    InstallerSha256: $installerHash
ManifestType: installer
ManifestVersion: 1.12.0
"@ -replace "`r`n", "`n"
$installerYaml = $installerYaml.TrimEnd("`n") + "`n"

$localeYaml = @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.1.12.0.schema.json
PackageIdentifier: $packageId
PackageVersion: $Version
PackageLocale: pt-BR
Publisher: WinProvision
PublisherUrl: $repoUrl
PublisherSupportUrl: $repoUrl/issues
PrivacyUrl: $repoUrl/blob/main/PRIVACY.md
PackageName: WinProvision Store
PackageUrl: $repoUrl
License: MIT
LicenseUrl: $repoUrl/blob/main/LICENSE
ShortDescription: Gerenciador e provisionador de aplicativos para Windows com suporte a WinGet, Microsoft Store e Chocolatey.
ReleaseNotesUrl: $repoUrl/releases/tag/v$Version
ManifestType: defaultLocale
ManifestVersion: 1.12.0
"@ -replace "`r`n", "`n"
$localeYaml = $localeYaml.TrimEnd("`n") + "`n"

$versionFile = Join-Path $targetDir "$packageId.yaml"
$installerFile = Join-Path $targetDir "$packageId.installer.yaml"
$localeFile = Join-Path $targetDir "$packageId.locale.pt-BR.yaml"

[System.IO.File]::WriteAllText($versionFile, $versionYaml, $utf8NoBom)
[System.IO.File]::WriteAllText($installerFile, $installerYaml, $utf8NoBom)
[System.IO.File]::WriteAllText($localeFile, $localeYaml, $utf8NoBom)

Write-Host "Manifestos WinGet gerados em: $targetDir"
Write-Host "  SHA-256:      $installerHash"
if (-not [string]::IsNullOrWhiteSpace($productCode)) {
    Write-Host "  ProductCode:  $productCode"
} else {
    Write-Host "  ProductCode:  (omitido)"
}

if (-not $SkipValidate) {
    Write-Host "Validando manifestos com winget validate..."
    & winget validate --manifest $targetDir --disable-interactivity
    if ($LASTEXITCODE -ne 0) {
        throw "winget validate falhou com código $LASTEXITCODE."
    }
}

if ($Submit) {
    if ($env:GITHUB_REPOSITORY -ne 'winprovision/WinProvision-Store') {
        throw "Submissão ao WinGet permitida apenas no repositório oficial winprovision/WinProvision-Store (atual: '$($env:GITHUB_REPOSITORY)')."
    }
    if ($env:GITHUB_REF -ne 'refs/heads/main') {
        throw "Submissão ao WinGet permitida apenas a partir de refs/heads/main (atual: '$($env:GITHUB_REF)')."
    }
    if ([string]::IsNullOrWhiteSpace($env:WINGET_CREATE_GITHUB_TOKEN)) {
        throw 'Variável de ambiente WINGET_CREATE_GITHUB_TOKEN ausente ou vazia.'
    }

    [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12
    $tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("winget-submit-" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $tempDir | Out-Null

    try {
        $downloadedInstaller = Join-Path $tempDir "WinProvision.Store-$Version-x64.msi"
        Write-Host "Baixando instalador público para conferência de SHA-256: $installerUrl"
        Invoke-WebRequest -Uri $installerUrl -OutFile $downloadedInstaller -UseBasicParsing
        $downloadedHash = (Get-FileHash -LiteralPath $downloadedInstaller -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($downloadedHash -ne $installerHash) {
            throw "SHA-256 do instalador público diverge do local. Local=$installerHash Público=$downloadedHash"
        }

        $wingetCreatePath = Join-Path $tempDir 'wingetcreate.exe'
        Write-Host "Baixando wingetcreate v1.12.13.0..."
        Invoke-WebRequest -Uri $wingetCreateUrl -OutFile $wingetCreatePath -UseBasicParsing
        $toolHash = (Get-FileHash -LiteralPath $wingetCreatePath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($toolHash -ne $wingetCreateSha256) {
            throw "SHA-256 do wingetcreate inválido. Esperado=$wingetCreateSha256 Obtido=$toolHash"
        }

        Write-Host "Submetendo manifesto ao repositório WinGet..."
        & $wingetCreatePath submit --token $env:WINGET_CREATE_GITHUB_TOKEN --prtitle "New version: WinProvision.Store version $Version" --no-open $targetDir
        if ($LASTEXITCODE -ne 0) {
            throw "wingetcreate submit falhou com código $LASTEXITCODE."
        }
    } finally {
        if (Test-Path -LiteralPath $tempDir) {
            Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

exit 0
