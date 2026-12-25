# Gera ícone, imagens e licença do instalador. Rodar só quando a identidade visual ou o LICENSE mudarem.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot 'assets'
New-Item -ItemType Directory -Force $out | Out-Null
$logo = [System.Drawing.Image]::FromFile((Join-Path $PSScriptRoot 'assets\package-logo.png'))
# Desenho de uma tela só: as três telas viram borrão até 32 px.
$small = [System.Drawing.Image]::FromFile((Join-Path $PSScriptRoot 'assets\package-logo-small.png'))

function New-Canvas([int]$w, [int]$h) {
    $bmp = [System.Drawing.Bitmap]::new($w, $h, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([System.Drawing.Color]::White)
    $bmp, $g
}

function Fill-RoundedRect($g, $brush, [float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $g.SmoothingMode = 'AntiAlias'
    $g.FillPath($brush, $path)
    $path.Dispose()
}

$graphite = [System.Drawing.Color]::FromArgb(15, 23, 42)
$blue = [System.Drawing.Color]::FromArgb(56, 189, 248)

# Fundo das telas de boas-vindas e conclusão: faixa grafite à esquerda com acento azul; o texto do MSI fica à direita.
$bmp, $g = New-Canvas 493 312
$g.FillRectangle([System.Drawing.SolidBrush]::new($graphite), 0, 0, 164, 312)
$g.FillRectangle([System.Drawing.SolidBrush]::new($blue), 160, 0, 4, 312)
Fill-RoundedRect $g ([System.Drawing.Brushes]::White) 34 56 96 96 20
$g.DrawImage($logo, 42, 64, 80, 80)
$center = [System.Drawing.StringFormat]::new(); $center.Alignment = 'Center'
$font = [System.Drawing.Font]::new('Segoe UI Semibold', 13)
$g.DrawString("WinProvision`nStore", $font, [System.Drawing.Brushes]::White, [System.Drawing.RectangleF]::new(0, 172, 164, 60), $center)
$bmp.Save((Join-Path $out 'dialog.bmp'), [System.Drawing.Imaging.ImageFormat]::Bmp); $g.Dispose(); $bmp.Dispose()

# Cabeçalho das demais telas: o MSI escreve o título à esquerda, então a marca fica só à direita.
$bmp, $g = New-Canvas 493 58
$g.FillRectangle([System.Drawing.SolidBrush]::new($graphite), 429, 0, 64, 58)
$g.FillRectangle([System.Drawing.SolidBrush]::new($blue), 425, 0, 4, 58)
Fill-RoundedRect $g ([System.Drawing.Brushes]::White) 439 7 44 44 10
$g.DrawImage($logo, 443, 11, 36, 36)
$bmp.Save((Join-Path $out 'banner.bmp'), [System.Drawing.Imaging.ImageFormat]::Bmp); $g.Dispose(); $bmp.Dispose()

# Ícone .ico com entradas PNG.
$sizes = 16, 24, 32, 48, 64, 128, 256
$images = foreach ($s in $sizes) {
    $b = [System.Drawing.Bitmap]::new($s, $s); $g = [System.Drawing.Graphics]::FromImage($b)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.DrawImage($(if ($s -le 32) { $small } else { $logo }), 0, 0, $s, $s)
    $ms = [System.IO.MemoryStream]::new(); $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $b.Dispose()
    , $ms.ToArray()
}
$w = [System.IO.BinaryWriter]::new([System.IO.File]::Create((Join-Path $out 'winprovision.ico')))
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $d = [byte]($sizes[$i] % 256)
    $w.Write($d); $w.Write($d); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset); $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write([byte[]]$img) }
$w.Dispose(); $logo.Dispose(); $small.Dispose()

# Licença em RTF, a partir do LICENSE do repositório.
$text = (Get-Content (Join-Path $PSScriptRoot '..\LICENSE') -Raw) -replace '\\', '\\' -replace '\{', '\{' -replace '\}', '\}' -replace "`r?`n", "\par`r`n"
Set-Content (Join-Path $out 'license.rtf') "{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}\f0\fs18`r`n$text}" -Encoding ascii
