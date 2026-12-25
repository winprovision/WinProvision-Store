<#
.SYNOPSIS
    Audita a integridade do repositório WinProvision.Next antes de commits e no CI.

.DESCRIPTION
    Executa verificações determinísticas compatíveis com Windows PowerShell 5.1 e PowerShell 7+:
      1. Presença dos arquivos obrigatórios da raiz e de .github/.
      2. Integridade SHA-256 de todas as ferramentas em Tools/*/tool.json e alinhamento com ToolPins.cs.
      3. Ausência de bin/, obj/ ou .vs/ na árvore do Git.
      4. Varredura contra padrões comuns de segredos em arquivos de texto.
      5. Hardening dos workflows em .github/workflows/*.yml (actions pinadas por SHA-1 de 40 hex e sem pull_request_target).
      6. Validação de links locais relativos nos arquivos Markdown da raiz, de .github/, de docs/** e nos READMEs de installer/, samples/ e Tools/.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$utf8 = [System.Text.Encoding]::UTF8
$errors = New-Object 'System.Collections.Generic.List[string]'

# 1. Arquivos obrigatórios
$requiredFiles = @(
    'README.md',
    'LICENSE',
    'AGENTS.md',
    'CLAUDE.md',
    '.github/CONTRIBUTING.md',
    '.github/CODE_OF_CONDUCT.md',
    '.github/SECURITY.md',
    'PRIVACY.md',
    'THIRD-PARTY-NOTICES.md',
    'CHANGELOG.md',
    'global.json',
    'WinProvision.Next.slnx',
    '.github/CODEOWNERS',
    '.github/dependabot.yml',
    '.github/workflows/ci.yml',
    '.github/workflows/codeql.yml',
    '.github/workflows/release.yml',
    '.github/workflows/winget-publication.yml',
    'scripts/release/New-ReleaseBundle.ps1',
    'scripts/release/New-WingetManifest.ps1'
)

foreach ($relPath in $requiredFiles) {
    $fullPath = Join-Path $root ($relPath -replace '/', [System.IO.Path]::DirectorySeparatorChar)
    if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
        $errors.Add("[ARQUIVO] Obrigatório ausente: $relPath")
    }
}

# 2. Integridade de Tools/*/tool.json e alinhamento com ToolPins.cs
$toolPinsRel = 'src/Foundation/WinProvision.Core/Tools/ToolPins.cs'
$toolPinsPath = Join-Path $root ($toolPinsRel -replace '/', [System.IO.Path]::DirectorySeparatorChar)
$toolPinsContent = ''
if (Test-Path -LiteralPath $toolPinsPath -PathType Leaf) {
    $toolPinsContent = [System.IO.File]::ReadAllText($toolPinsPath, $utf8)
} else {
    $errors.Add("[TOOLS] Arquivo ausente: $toolPinsRel")
}

$toolsDir = Join-Path $root 'Tools'
$toolManifests = @()
if (Test-Path -LiteralPath $toolsDir -PathType Container) {
    $toolManifests = @(
        Get-ChildItem -LiteralPath $toolsDir -Directory |
            Sort-Object -Property Name |
            ForEach-Object { Join-Path $_.FullName 'tool.json' } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }
    )
} else {
    $errors.Add('[TOOLS] Pasta Tools/ ausente.')
}

$checkedBinaries = 0
foreach ($toolJson in $toolManifests) {
    $toolDir = Split-Path -Parent $toolJson
    $toolFolderName = Split-Path -Leaf $toolDir
    $manifestRel = "Tools/$toolFolderName/tool.json"

    try {
        $manifest = [System.IO.File]::ReadAllText($toolJson, $utf8) | ConvertFrom-Json
    } catch {
        $errors.Add("[TOOLS] Falha ao ler JSON de ${manifestRel}: $($_.Exception.Message)")
        continue
    }

    $toolName = [string]$manifest.name
    if ([string]::IsNullOrWhiteSpace($toolName)) {
        $errors.Add("[TOOLS] Campo 'name' ausente ou vazio em $manifestRel")
        $toolName = $toolFolderName
    }

    if ($null -eq $manifest.binaries) {
        $errors.Add("[TOOLS] Campo 'binaries' ausente em $manifestRel")
        continue
    }

    foreach ($prop in $manifest.binaries.PSObject.Properties) {
        $checkedBinaries++
        $runtime = $prop.Name
        $relativeBin = [string]$prop.Value
        $binPath = Join-Path $toolDir ($relativeBin -replace '/', [System.IO.Path]::DirectorySeparatorChar)

        if (-not (Test-Path -LiteralPath $binPath -PathType Leaf)) {
            $errors.Add("[TOOLS] Binário ausente para $toolName/$runtime ($relativeBin) em $manifestRel")
            continue
        }

        $actualHash = (Get-FileHash -LiteralPath $binPath -Algorithm SHA256).Hash.ToLowerInvariant()

        $expectedHashProp = $null
        if ($null -ne $manifest.sha256) {
            $expectedHashProp = $manifest.sha256.PSObject.Properties[$runtime]
        }

        if ($null -eq $expectedHashProp -or [string]::IsNullOrWhiteSpace([string]$expectedHashProp.Value)) {
            $errors.Add("[TOOLS] Hash sha256.$runtime ausente em $manifestRel")
            continue
        }

        $expectedHash = ([string]$expectedHashProp.Value).Trim().ToLowerInvariant()
        if ($actualHash -ne $expectedHash) {
            $errors.Add("[TOOLS] SHA-256 divergente para $toolName/$runtime em ${manifestRel}: esperado=$expectedHash real=$actualHash")
        }

        if ($toolPinsContent) {
            $pinKey = "$toolName/$runtime"
            $escapedKey = [regex]::Escape($pinKey)
            $escapedHash = [regex]::Escape($actualHash)

            if ($toolPinsContent.IndexOf("`"$pinKey`"", [System.StringComparison]::Ordinal) -lt 0) {
                $errors.Add("[TOOLS] Chave `"$pinKey`" ausente em $toolPinsRel")
            } elseif ($toolPinsContent.IndexOf($actualHash, [System.StringComparison]::OrdinalIgnoreCase) -lt 0) {
                $errors.Add("[TOOLS] SHA-256 de $pinKey ($actualHash) ausente em $toolPinsRel")
            } elseif (-not [regex]::IsMatch($toolPinsContent, "\[`"$escapedKey`"\]\s*=\s*`"$escapedHash`"", [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)) {
                $errors.Add("[TOOLS] Entrada [$pinKey] em $toolPinsRel não corresponde ao SHA-256 real ($actualHash)")
            }
        }
    }
}

# 3. Listagem de arquivos via Git (rastreados + não rastreados não ignorados)
$gitFilesOutput = & git -c core.quotepath=false -C $root ls-files --cached --others --exclude-standard
if ($LASTEXITCODE -ne 0) {
    $errors.Add("[GIT] Falha ao executar git ls-files (código $LASTEXITCODE).")
    $gitFiles = @()
} else {
    $gitFiles = @($gitFilesOutput | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique)
}

$artifactDirPattern = '(^|/)(bin|obj|\.vs)/'
$textExtensions = @(
    '.md', '.cs', '.axaml', '.ps1', '.yml', '.yaml', '.json',
    '.txt', '.props', '.targets', '.csproj', '.wxs', '.wxl'
)
$secretPattern = '(gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,}|AKIA[0-9A-Z]{16}|sk-(?:proj-)?[A-Za-z0-9_-]{32,}|-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----)'
$secretRegex = [regex]::new($secretPattern, [System.Text.RegularExpressions.RegexOptions]::Compiled)
$workflowFiles = New-Object 'System.Collections.Generic.List[string]'
$scannedTextFiles = 0

foreach ($rawRel in $gitFiles) {
    $rel = $rawRel -replace '\\', '/'

    if ($rel -match $artifactDirPattern) {
        $errors.Add("[GIT] Artefato proibido na árvore do repositório: $rel")
        continue
    }

    if ($rel -match '^\.github/workflows/[^/]+\.yml$') {
        $workflowFiles.Add($rel)
    }

    $ext = [System.IO.Path]::GetExtension($rel).ToLowerInvariant()
    if ($textExtensions -notcontains $ext) {
        continue
    }

    # Exclui o próprio script para evitar falso positivo na regex de detecção.
    if ($rel -ieq 'scripts/ci/Check-Repository.ps1') {
        continue
    }

    $fullPath = Join-Path $root ($rel -replace '/', [System.IO.Path]::DirectorySeparatorChar)
    if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
        continue
    }

    $scannedTextFiles++
    $lines = [System.IO.File]::ReadAllLines($fullPath, $utf8)
    for ($i = 0; $i -lt $lines.Length; $i++) {
        if ($secretRegex.IsMatch($lines[$i])) {
            $errors.Add("[SEGREDO] Possível segredo detectado em $rel (linha $($i + 1)).")
        }
    }
}

# 4. Hardening de workflows em .github/workflows/*.yml
foreach ($wfRel in $workflowFiles) {
    $wfPath = Join-Path $root ($wfRel -replace '/', [System.IO.Path]::DirectorySeparatorChar)
    if (-not (Test-Path -LiteralPath $wfPath -PathType Leaf)) {
        continue
    }

    $lines = [System.IO.File]::ReadAllLines($wfPath, $utf8)
    for ($i = 0; $i -lt $lines.Length; $i++) {
        $line = $lines[$i]
        $trimmed = $line.Trim()

        if ($trimmed.StartsWith('#') -or $trimmed.Length -eq 0) {
            continue
        }

        if ($line -match '(?:^|[\s,{])pull_request_target\s*:') {
            $errors.Add("[WORKFLOW] Gatilho proibido 'pull_request_target:' em $wfRel (linha $($i + 1)).")
        }

        if ($line -match '^\s*(?:-\s*)?uses\s*:\s*(.+)$') {
            $usesRaw = $Matches[1]
            $commentIdx = $usesRaw.IndexOf('#')
            if ($commentIdx -ge 0) {
                $usesRaw = $usesRaw.Substring(0, $commentIdx)
            }
            $usesValue = $usesRaw.Trim().Trim("'", '"')

            if (-not $usesValue.StartsWith('./')) {
                if ($usesValue -notmatch '@[0-9a-f]{40}$') {
                    $errors.Add("[WORKFLOW] Action não pinada por SHA de 40 caracteres em $wfRel (linha $($i + 1)): $usesValue")
                }
            }
        }
    }
}

# 5. Validação de links locais relativos nos arquivos Markdown da raiz, .github/, docs/** e subpastas
$fixedMarkdownFiles = @(
    'README.md',
    'AGENTS.md',
    'CLAUDE.md',
    'GEMINI.md',
    '.github/CONTRIBUTING.md',
    '.github/SECURITY.md',
    'PRIVACY.md',
    '.github/CODE_OF_CONDUCT.md',
    'CHANGELOG.md',
    'THIRD-PARTY-NOTICES.md',
    'installer/README.md',
    'samples/README.md',
    'Tools/README.md'
)
$docsMarkdownFiles = @(
    $gitFiles |
        ForEach-Object { $_ -replace '\\', '/' } |
        Where-Object { $_ -match '(?i)^docs/.*\.md$' } |
        Sort-Object -Unique
)
$markdownFilesToCheck = @($fixedMarkdownFiles + $docsMarkdownFiles | Select-Object -Unique)
$inlineCodeRegex = [regex]::new('(`+)(?!`)(.*?)(?<!`)\1(?!`)', [System.Text.RegularExpressions.RegexOptions]::Compiled)
$mdLinkRegex = [regex]::new('\[[^\]]*\]\(([^)]+)\)', [System.Text.RegularExpressions.RegexOptions]::Compiled)
$checkedLinks = 0

foreach ($mdRel in $markdownFilesToCheck) {
    $mdPath = Join-Path $root ($mdRel -replace '/', [System.IO.Path]::DirectorySeparatorChar)
    if (-not (Test-Path -LiteralPath $mdPath -PathType Leaf)) {
        continue
    }

    $lines = [System.IO.File]::ReadAllLines($mdPath, $utf8)
    $inFence = $false
    $fenceLength = 0

    for ($i = 0; $i -lt $lines.Length; $i++) {
        $line = $lines[$i]

        if (-not $inFence) {
            if ($line -match '^[ \t]*(`{3,})') {
                $inFence = $true
                $fenceLength = $Matches[1].Length
                continue
            }
        } else {
            if ($line -match '^[ \t]*(`{3,})[ \t]*$' -and $Matches[1].Length -ge $fenceLength) {
                $inFence = $false
                $fenceLength = 0
            }
            continue
        }

        $sanitized = $inlineCodeRegex.Replace($line, '')
        $linkMatches = $mdLinkRegex.Matches($sanitized)

        foreach ($m in $linkMatches) {
            $rawTarget = $m.Groups[1].Value.Trim()
            if ([string]::IsNullOrWhiteSpace($rawTarget)) {
                continue
            }

            if ($rawTarget -match '^(https?://|mailto:|#)' -or $rawTarget.Contains('<') -or $rawTarget.Contains('>')) {
                continue
            }

            $targetPart = ($rawTarget -split '\s+', 2)[0]
            $anchorIdx = $targetPart.IndexOf('#')
            if ($anchorIdx -ge 0) {
                $targetPart = $targetPart.Substring(0, $anchorIdx)
            }

            if ([string]::IsNullOrWhiteSpace($targetPart)) {
                continue
            }

            $unescaped = [System.Uri]::UnescapeDataString($targetPart)
            $candidate = Join-Path (Split-Path -Parent $mdPath) ($unescaped -replace '/', [System.IO.Path]::DirectorySeparatorChar)
            $checkedLinks++

            if (-not (Test-Path -LiteralPath $candidate)) {
                $errors.Add("[LINK] Link local quebrado em $mdRel (linha $($i + 1)): $rawTarget")
            }
        }
    }
}

if ($errors.Count -gt 0) {
    throw ($errors -join [Environment]::NewLine)
}

Write-Output "Check-Repository OK: $($requiredFiles.Count) arquivos obrigatórios, $($toolManifests.Count) ferramentas ($checkedBinaries binários), $($gitFiles.Count) arquivos no Git ($scannedTextFiles textos escaneados), $($workflowFiles.Count) workflows, $($markdownFilesToCheck.Count) docs Markdown ($checkedLinks links locais)."
exit 0
