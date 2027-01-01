<#
.SYNOPSIS
    Valida os catálogos em data/windows-releases.json e detecta novas versões GA do Windows 11.

.DESCRIPTION
    1. Valida o esquema e os domínios permitidos (https://download.microsoft.com e https://go.microsoft.com).
    2. Testa cada catálogo listado (baixa XML ou CAB + expand.exe, verifica x64/pt-br/en-us, hash e HEAD de amostra).
    3. Consulta a tabela oficial do Microsoft Learn (windows11-release-information), ignorando versões restritas a
       dispositivos novos (como 26H1).
    4. Verifica se os fwlinks da Media Creation Tool (2156292 / 841361) passaram a entregar versão mais nova.
    5. Quando -OverrideVersion e -OverrideDownloadCenterId são passados (workflow_dispatch), resolve e valida o
       catálogo no Download Center e atualiza data/windows-releases.json.
#>
[CmdletBinding()]
param(
    [string]$CatalogPath = 'data/windows-releases.json',
    [switch]$CheckOnly,
    [string]$OverrideVersion = '',
    [string]$OverrideDownloadCenterId = '',
    [string]$OutputJsonPath = ''
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$fullCatalogPath = if ([System.IO.Path]::IsPathRooted($CatalogPath)) { $CatalogPath } else { Join-Path $repoRoot $CatalogPath }
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$headers = @{
    'User-Agent'      = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36'
    'Accept'          = 'text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8'
    'Accept-Language' = 'en-US,en;q=0.9'
}

function Test-TrustedCatalogUrl([string]$Url) {
    $uri = $null
    if (-not [System.Uri]::TryCreate($Url, [System.UriKind]::Absolute, [ref]$uri)) { return $false }
    if ($uri.Scheme -ne 'https' -or -not [string]::IsNullOrEmpty($uri.UserInfo)) { return $false }
    return @('download.microsoft.com', 'go.microsoft.com') -contains $uri.Host.ToLowerInvariant()
}

function Test-WindowsCatalog([string]$Url, [string]$Format, [string]$WorkDir) {
    if (-not (Test-TrustedCatalogUrl $Url)) {
        return [pscustomobject]@{ Ok = $false; Detail = "URL não confiável: $Url"; SampleFileName = '' }
    }

    $downloadPath = Join-Path $WorkDir ("cat-" + [Guid]::NewGuid().ToString('N') + $(if ($Format -eq 'cab') { '.cab' } else { '.xml' }))
    try {
        Invoke-WebRequest -Uri $Url -Headers $headers -OutFile $downloadPath -UseBasicParsing -TimeoutSec 30
        $xmlPath = $downloadPath
        if ($Format -eq 'cab') {
            $extractDir = Join-Path $WorkDir ("ext-" + [Guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Force -Path $extractDir | Out-Null
            & (Join-Path ([Environment]::SystemDirectory) 'expand.exe') '-R' '-F:products.xml' $downloadPath $extractDir | Out-Null
            $xmlPath = Join-Path $extractDir 'products.xml'
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $xmlPath -PathType Leaf)) {
                return [pscustomobject]@{ Ok = $false; Detail = "Falha ao extrair products.xml de $Url"; SampleFileName = '' }
            }
        }

        $doc = New-Object System.Xml.XmlDocument
        $doc.XmlResolver = $null
        $settings = New-Object System.Xml.XmlReaderSettings
        $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
        $fs = [System.IO.File]::OpenRead($xmlPath)
        try {
            $reader = [System.Xml.XmlReader]::Create($fs, $settings)
            try { $doc.Load($reader) } finally { $reader.Dispose() }
        } finally {
            $fs.Dispose()
        }

        $files = @($doc.SelectNodes('//File') | Where-Object { $_.Architecture -eq 'x64' })
        if ($files.Count -eq 0) {
            return [pscustomobject]@{ Ok = $false; Detail = "Nenhuma entrada x64 em $Url"; SampleFileName = '' }
        }

        $langs = @($files | ForEach-Object { ($_.LanguageCode + '').ToLowerInvariant() } | Sort-Object -Unique)
        if ($langs -notcontains 'pt-br' -or $langs -notcontains 'en-us') {
            return [pscustomobject]@{ Ok = $false; Detail = "Idiomas obrigatórios (pt-br/en-us) ausentes em $Url"; SampleFileName = '' }
        }

        $sample = $files | Where-Object { ($_.LanguageCode + '').ToLowerInvariant() -eq 'pt-br' } | Select-Object -First 1
        $hash = if ($sample.Sha256) { $sample.Sha256.Trim() } else { ($sample.Sha1 + '').Trim() }
        if ($hash -notmatch '^[0-9a-fA-F]{40}$|^[0-9a-fA-F]{64}$') {
            return [pscustomobject]@{ Ok = $false; Detail = "Hash inválido em amostra de $Url"; SampleFileName = $sample.FileName }
        }

        $esdUri = $null
        if (-not [System.Uri]::TryCreate($sample.FilePath, [System.UriKind]::Absolute, [ref]$esdUri) -or
            -not ($esdUri.Host.Equals('dl.delivery.mp.microsoft.com', [System.StringComparison]::OrdinalIgnoreCase))) {
            return [pscustomobject]@{ Ok = $false; Detail = "Host de ESD inesperado: $($sample.FilePath)"; SampleFileName = $sample.FileName }
        }

        $req = [System.Net.HttpWebRequest]::Create($esdUri)
        $req.Method = 'HEAD'
        $req.Timeout = 15000
        $resp = $req.GetResponse()
        $status = [int]$resp.StatusCode
        $resp.Close()
        if ($status -lt 200 -or $status -ge 300) {
            return [pscustomobject]@{ Ok = $false; Detail = "HEAD ESD retornou HTTP $status"; SampleFileName = $sample.FileName }
        }

        return [pscustomobject]@{ Ok = $true; Detail = "OK ($($langs.Count) idiomas x64, amostra $($sample.FileName))"; SampleFileName = [string]$sample.FileName }
    } catch {
        return [pscustomobject]@{ Ok = $false; Detail = $_.Exception.Message; SampleFileName = '' }
    }
}

function Resolve-FwlinkTarget([string]$Url) {
    try {
        $req = [System.Net.HttpWebRequest]::Create($Url)
        $req.Method = 'HEAD'
        $req.AllowAutoRedirect = $false
        $req.UserAgent = $headers['User-Agent']
        $req.Timeout = 15000
        try {
            $resp = $req.GetResponse()
            $loc = $resp.Headers['Location']
            $resp.Close()
            return [string]$loc
        } catch [System.Net.WebException] {
            if ($_.Exception.Response) {
                $loc = $_.Exception.Response.Headers['Location']
                $_.Exception.Response.Close()
                return [string]$loc
            }
            return ''
        }
    } catch {
        return ''
    }
}

$catalog = Get-Content -LiteralPath $fullCatalogPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($catalog.schemaVersion -ne 1 -or -not $catalog.releases -or $catalog.releases.Count -eq 0) {
    throw "Esquema inválido em $fullCatalogPath"
}

$workDir = Join-Path ([System.IO.Path]::GetTempPath()) ("wp-rel-check-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $workDir | Out-Null

$errors = New-Object 'System.Collections.Generic.List[string]'
$notes = New-Object 'System.Collections.Generic.List[string]'
$action = 'ok'
$detectedVersion = ''
$resolvedUrl = ''
$branchName = ''

try {
    # 1. Testa todos os catálogos atuais.
    foreach ($rel in $catalog.releases) {
        $res = Test-WindowsCatalog -Url $rel.catalogUrl -Format $rel.catalogFormat -WorkDir $workDir
        if ($res.Ok) {
            $notes.Add("- $($rel.displayName): $($res.Detail)")
        } else {
            $errors.Add("- $($rel.displayName): $($res.Detail)")
        }
    }

    # 2. Checa fwlinks da Media Creation Tool.
    $fw11 = Resolve-FwlinkTarget 'https://go.microsoft.com/fwlink/?LinkId=2156292'
    $fw10 = Resolve-FwlinkTarget 'https://go.microsoft.com/fwlink/?LinkId=841361'
    $notes.Add("- fwlink 2156292 (Win11): $fw11")
    $notes.Add("- fwlink 841361 (Win10): $fw10")

    # 3. Override explícito via workflow_dispatch (Download Center ID).
    if (-not [string]::IsNullOrWhiteSpace($OverrideVersion) -and -not [string]::IsNullOrWhiteSpace($OverrideDownloadCenterId)) {
        $ver = $OverrideVersion.Trim().ToUpperInvariant()
        if ($ver -notmatch '^\d{2}H[12]$') {
            throw "OverrideVersion inválido: '$ver' (esperado ex.: 27H2)."
        }
        $dcId = $OverrideDownloadCenterId.Trim()
        if ($dcId -notmatch '^\d+$') {
            throw "OverrideDownloadCenterId inválido: '$dcId'."
        }

        $dcPage = (Invoke-WebRequest -Uri "https://www.microsoft.com/en-us/download/details.aspx?id=$dcId" -Headers $headers -UseBasicParsing -TimeoutSec 20).Content
        $urlMatch = [regex]::Match($dcPage, 'https://download\.microsoft\.com/download/[^"''\s<>]+/products\.xml')
        if (-not $urlMatch.Success) {
            $errors.Add("- Download Center id=$dcId não expôs uma URL products.xml válida.")
            $action = 'issue_needed'
            $detectedVersion = $ver
        } else {
            $resolvedUrl = $urlMatch.Value
            $test = Test-WindowsCatalog -Url $resolvedUrl -Format 'xml' -WorkDir $workDir
            if (-not $test.Ok) {
                $errors.Add("- Catálogo $ver (id=$dcId) falhou na validação: $($test.Detail)")
                $action = 'issue_needed'
                $detectedVersion = $ver
            } else {
                $notes.Add("- Novo catálogo $ver validado: $resolvedUrl ($($test.Detail))")
                $detectedVersion = $ver
                $action = 'pr_ready'
                $branchName = "chore/windows-releases-$($ver.ToLowerInvariant())"
                if (-not $CheckOnly) {
                    $newId = "win11-$($ver.ToLowerInvariant())"
                    $updatedReleases = New-Object 'System.Collections.Generic.List[object]'
                    $updatedReleases.Add([pscustomobject]@{
                        id            = $newId
                        osFamily      = 'win11'
                        version       = $ver
                        displayName   = "Windows 11 $ver"
                        isDefault     = $true
                        catalogUrl    = $resolvedUrl
                        catalogFormat = 'xml'
                    })
                    foreach ($existing in $catalog.releases) {
                        if ($existing.id -ieq $newId) { continue }
                        $isDef = if ($existing.osFamily -eq 'win11') { $false } else { [bool]$existing.isDefault }
                        $updatedReleases.Add([pscustomobject]@{
                            id            = $existing.id
                            osFamily      = $existing.osFamily
                            version       = $existing.version
                            displayName   = $existing.displayName
                            isDefault     = $isDef
                            catalogUrl    = $existing.catalogUrl
                            catalogFormat = $existing.catalogFormat
                        })
                    }
                    $newDoc = [pscustomobject]@{
                        schemaVersion = 1
                        updatedAt     = (Get-Date).ToUniversalTime().ToString('yyyy-MM-dd')
                        releases      = $updatedReleases
                    }
                    [System.IO.File]::WriteAllText($fullCatalogPath, ($newDoc | ConvertTo-Json -Depth 5) + "`n", $utf8NoBom)
                }
            }
        }
    } else {
        # 4. Consulta tabela oficial do Microsoft Learn (ignora versões restritas a dispositivos novos, como 26H1).
        try {
            $learnHtml = (Invoke-WebRequest -Uri 'https://learn.microsoft.com/en-us/windows/release-health/windows11-release-information' -Headers $headers -UseBasicParsing -TimeoutSec 20).Content
            $plainLearn = [regex]::Replace($learnHtml, '<[^>]+>', ' ') -replace '\s+', ' '
            $tableMatch = [regex]::Match($learnHtml, '<table[^>]*>.*?</table>', [System.Text.RegularExpressions.RegexOptions]::Singleline)
            if (-not $tableMatch.Success) {
                $errors.Add('- Não foi possível localizar a tabela de versões na página do Microsoft Learn.')
            } else {
                $knownWin11 = @($catalog.releases | Where-Object { $_.osFamily -eq 'win11' } | ForEach-Object { $_.version.ToUpperInvariant() })
                $rows = [regex]::Matches($tableMatch.Value, '<tr[^>]*>(.*?)</tr>', [System.Text.RegularExpressions.RegexOptions]::Singleline)
                foreach ($row in $rows) {
                    $cells = @([regex]::Matches($row.Groups[1].Value, '<t[hd][^>]*>(.*?)</t[hd]>', [System.Text.RegularExpressions.RegexOptions]::Singleline) | ForEach-Object {
                        ([regex]::Replace($_.Groups[1].Value, '<[^>]+>', '') -replace '\s+', ' ').Trim()
                    })
                    if ($cells.Count -lt 3) { continue }
                    $ver = $cells[0].ToUpperInvariant()
                    if ($ver -notmatch '^\d{2}H[12]$') { continue }
                    if ($knownWin11 -contains $ver) { continue }

                    $scopedToNewDevices = [regex]::IsMatch(
                        $plainLearn,
                        "version\s+$([regex]::Escape($ver))\s+is\s+scoped\s+to\s+support\s+new\s+devices|not\s+offered\s+as\s+an\s+in-place\s+update.{0,80}$([regex]::Escape($ver))",
                        [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
                    if ($scopedToNewDevices) {
                        $notes.Add("- Versão $ver ignorada: restrita a dispositivos novos segundo o Microsoft Learn.")
                        continue
                    }

                    $detectedVersion = $ver
                    $notes.Add("- Nova versão geral do Windows 11 detectada no Microsoft Learn: $ver (sem catálogo conhecido no repositório).")
                    $action = 'issue_needed'
                    break
                }
            }
        } catch {
            $errors.Add("- Falha ao consultar Microsoft Learn: $($_.Exception.Message)")
        }
    }

    if ($errors.Count -gt 0 -and $action -eq 'ok') {
        $action = 'issue_needed'
    }

    $summaryLines = New-Object 'System.Collections.Generic.List[string]'
    $summaryLines.Add("## Verificação de versões do Windows ($((Get-Date).ToUniversalTime().ToString('yyyy-MM-dd')))")
    $summaryLines.Add('')
    $summaryLines.Add("**Ação:** ``$action``")
    if ($detectedVersion) { $summaryLines.Add("**Versão detectada:** ``$detectedVersion``") }
    if ($resolvedUrl) { $summaryLines.Add("**Catálogo resolvido:** $resolvedUrl") }
    if ($notes.Count -gt 0) {
        $summaryLines.Add('')
        $summaryLines.Add('### Verificações')
        foreach ($n in $notes) { $summaryLines.Add($n) }
    }
    if ($errors.Count -gt 0) {
        $summaryLines.Add('')
        $summaryLines.Add('### Falhas / Pendências')
        foreach ($e in $errors) { $summaryLines.Add($e) }
    }
    $summary = ($summaryLines -join "`n")

    $output = [pscustomobject]@{
        action          = $action
        detectedVersion = $detectedVersion
        catalogUrl      = $resolvedUrl
        branchName      = $branchName
        errorCount      = $errors.Count
        summaryMarkdown = $summary
    }

    if (-not [string]::IsNullOrWhiteSpace($OutputJsonPath)) {
        $outDir = Split-Path -Parent $OutputJsonPath
        if ($outDir -and -not (Test-Path -LiteralPath $outDir)) {
            New-Item -ItemType Directory -Force -Path $outDir | Out-Null
        }
        [System.IO.File]::WriteAllText($OutputJsonPath, ($output | ConvertTo-Json -Depth 5) + "`n", $utf8NoBom)
    }

    Write-Output $summary
} finally {
    if (Test-Path -LiteralPath $workDir) {
        Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
