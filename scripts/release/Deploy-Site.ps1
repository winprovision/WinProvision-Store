<#
.SYNOPSIS
    Publica o site estático oficial (site/) no Cloudflare Pages (winprovisionstore.com.br).

.DESCRIPTION
    Executa o deploy via wrangler.cmd (evitando bloqueios de ExecutionPolicy do PowerShell 5.1)
    após validar a ausência de links legados proibidos na pasta site/.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts/release/Deploy-Site.ps1
#>
[CmdletBinding()]
param(
    [string] $ProjectName = 'winprovision-store',
    [string] $Branch = 'main'
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$siteDir = Join-Path $root 'site'

if (-not (Test-Path -LiteralPath $siteDir -PathType Container)) {
    throw "Pasta site/ não encontrada em: $siteDir"
}

# Valida ausência de referências legadas
$forbidden = @(
    'winprovision-services',
    'WinProvision\.Store-Setup\.exe',
    'docs/CLI\.md',
    'docs/cli\.md',
    'docs/arquitetura\.md',
    'docs/desempenho-e-recursos\.md',
    'docs/compilacao-e-distribuicao\.md',
    'docs/motores-e-tools\.md',
    'docs/installer-packages-e-offline\.md',
    'docs/provisionamento-e-unattend\.md',
    'docs/office\.md',
    'docs/plataforma-e-extensoes\.md',
    'docs/interface-grafica\.md'
)
$files = Get-ChildItem -LiteralPath $siteDir -Recurse -File -Include '*.html','*.css','*.js','*.xml','*.txt','*.webmanifest'
foreach ($pat in $forbidden) {
    $hits = $files | Select-String -Pattern $pat -CaseSensitive:($pat -eq 'docs/CLI\.md')
    if ($hits) {
        $details = ($hits | ForEach-Object { "$($_.Path):$($_.LineNumber): $($_.Line.Trim())" }) -join [Environment]::NewLine
        throw "Referência legada proibida encontrada ($pat):`n$details"
    }
}

$wrangler = Join-Path $env:APPDATA 'npm\wrangler.cmd'
if (-not (Test-Path -LiteralPath $wrangler -PathType Leaf)) {
    $cmd = Get-Command 'wrangler.cmd' -ErrorAction SilentlyContinue
    if (-not $cmd) {
        throw 'wrangler.cmd não encontrado. Instale com: npm install -g wrangler'
    }
    $wrangler = $cmd.Source
}

Write-Host "Publicando $siteDir no projeto Cloudflare Pages '$ProjectName' (branch: $Branch)..."
& $wrangler pages deploy $siteDir --project-name $ProjectName --branch $Branch --commit-dirty=true
if ($LASTEXITCODE -ne 0) {
    throw "Falha no deploy do Cloudflare Pages (exit code $LASTEXITCODE)."
}

Write-Host 'Deploy concluído com sucesso! Verifique https://winprovisionstore.com.br'
