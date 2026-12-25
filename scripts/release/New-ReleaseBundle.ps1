<#
.SYNOPSIS
    Gera o pacote completo de release do WinProvision Store (MSI, Setup.exe, SHA-256 e release.json).

.DESCRIPTION
    Executa installer/build-bundle.ps1 (que gera o MSI e o Setup.exe) com a parte numérica da versão (X.Y.Z exigida pelo WiX),
    copia os dois com o nome SemVer completo, gera os arquivos .sha256 e o manifesto release.json
    em UTF-8 sem BOM. Compatível com Windows PowerShell 5.1 e PowerShell 7+.

.EXAMPLE
    .\scripts\release\New-ReleaseBundle.ps1 -Version 2.0.0
    .\scripts\release\New-ReleaseBundle.ps1 -Version 2.0.0-beta.1 -OutDir artifacts\release
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z]+(\.[0-9A-Za-z]+)*)?$')]
    [string] $Version,

    [string] $CertificateThumbprint,

    [string] $OutDir = 'artifacts\release'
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
        # Em ambientes sem suporte COM do Windows Installer, segue sem ProductCode.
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
$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path

if ([System.IO.Path]::IsPathRooted($OutDir)) {
    $outDirPath = $OutDir
} else {
    $outDirPath = Join-Path $repoRoot $OutDir
}

# O WiX MSI exige ProductVersion numérica (X.Y.Z); sufixos de pré-lançamento ficam apenas no nome final/tag.
$msiVersion = ($Version -split '-', 2)[0]
$buildScript = Join-Path $repoRoot 'installer\build-bundle.ps1'
if (-not (Test-Path -LiteralPath $buildScript -PathType Leaf)) {
    throw "Script de build do instalador não encontrado: $buildScript"
}

$buildParams = @{
    Version = $msiVersion
}
if (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint)) {
    $buildParams.CertificateThumbprint = $CertificateThumbprint
}

Write-Host "Gerando MSI e Setup.exe com ProductVersion=$msiVersion (versão da release=$Version)..."
& $buildScript @buildParams

$sourceMsiPath = Join-Path $repoRoot "installer\artifacts\WinProvision.Store-$msiVersion-x64.msi"
if (-not (Test-Path -LiteralPath $sourceMsiPath -PathType Leaf)) {
    throw "MSI gerado não encontrado em: $sourceMsiPath"
}

if (-not (Test-Path -LiteralPath $outDirPath -PathType Container)) {
    New-Item -ItemType Directory -Force -Path $outDirPath | Out-Null
}
$resolvedOutDir = (Resolve-Path -LiteralPath $outDirPath).Path

$msiFileName = "WinProvision.Store-$Version-x64.msi"
$destMsiPath = Join-Path $resolvedOutDir $msiFileName
Copy-Item -LiteralPath $sourceMsiPath -Destination $destMsiPath -Force

$msiHash = (Get-FileHash -LiteralPath $destMsiPath -Algorithm SHA256).Hash.ToLowerInvariant()
$shaFileName = "$msiFileName.sha256"
$destShaPath = Join-Path $resolvedOutDir $shaFileName
[System.IO.File]::WriteAllText($destShaPath, "$msiHash  $msiFileName`n", $utf8NoBom)

$shaHash = (Get-FileHash -LiteralPath $destShaPath -Algorithm SHA256).Hash.ToLowerInvariant()
$msiInfo = Get-Item -LiteralPath $destMsiPath
$shaInfo = Get-Item -LiteralPath $destShaPath

$setupFileName = "WinProvision.Store-$Version-x64-Setup.exe"
$sourceSetupPath = Join-Path $repoRoot "installer\artifacts\WinProvision.Store-$msiVersion-x64-Setup.exe"
if (-not (Test-Path -LiteralPath $sourceSetupPath -PathType Leaf)) {
    throw "Setup.exe gerado não encontrado em: $sourceSetupPath"
}
$destSetupPath = Join-Path $resolvedOutDir $setupFileName
Copy-Item -LiteralPath $sourceSetupPath -Destination $destSetupPath -Force
$setupHash = (Get-FileHash -LiteralPath $destSetupPath -Algorithm SHA256).Hash.ToLowerInvariant()
$setupShaFileName = "$setupFileName.sha256"
$destSetupShaPath = Join-Path $resolvedOutDir $setupShaFileName
[System.IO.File]::WriteAllText($destSetupShaPath, "$setupHash  $setupFileName`n", $utf8NoBom)
$setupInfo = Get-Item -LiteralPath $destSetupPath
$setupShaInfo = Get-Item -LiteralPath $destSetupShaPath

$productCode = Get-MsiProductCode -MsiPath $destMsiPath

$commit = ''
try {
    $gitOutput = & git -C $repoRoot rev-parse HEAD 2>$null
    if ($LASTEXITCODE -eq 0 -and $null -ne $gitOutput) {
        $commit = ([string]$gitOutput).Trim()
    }
} catch {
    $commit = ''
}

$manifest = [ordered]@{
    schemaVersion = 1
    version       = $Version
    msiVersion    = $msiVersion
    tag           = "v$Version"
    commit        = $commit
    generatedUtc  = [DateTime]::UtcNow.ToString('o')
    upgradeCode   = '{8E1B7C52-3A4F-4D9E-9B61-2F7A5C0D4E13}'
    productCode   = $productCode
    files         = @(
        [ordered]@{
            name      = $msiFileName
            sizeBytes = [int64]$msiInfo.Length
            sha256    = $msiHash
        },
        [ordered]@{
            name      = $shaFileName
            sizeBytes = [int64]$shaInfo.Length
            sha256    = $shaHash
        },
        [ordered]@{
            name      = $setupFileName
            sizeBytes = [int64]$setupInfo.Length
            sha256    = $setupHash
        },
        [ordered]@{
            name      = $setupShaFileName
            sizeBytes = [int64]$setupShaInfo.Length
            sha256    = (Get-FileHash -LiteralPath $destSetupShaPath -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    )
}

$releaseJsonPath = Join-Path $resolvedOutDir 'release.json'
$releaseJson = ($manifest | ConvertTo-Json -Depth 5) + "`n"
[System.IO.File]::WriteAllText($releaseJsonPath, $releaseJson, $utf8NoBom)

Write-Host "Bundle de release gerado em: $resolvedOutDir"
Write-Host "  MSI:          $msiFileName ($msiHash)"
Write-Host "  Checksum:     $shaFileName"
Write-Host "  Setup.exe:    $setupFileName ($setupHash)"
Write-Host "  Manifesto:    release.json"
if (-not [string]::IsNullOrWhiteSpace($productCode)) {
    Write-Host "  ProductCode:  $productCode"
} else {
    Write-Host "  ProductCode:  (não disponível)"
}
exit 0
