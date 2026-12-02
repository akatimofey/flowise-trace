<#
.SYNOPSIS
  Generates the Flowise Trace application icon (src/FlowiseTrace.App/Assets/FlowiseTrace.ico) from one geometry.
  Deterministic, local only, no downloads, no dependencies beyond System.Drawing.

.DESCRIPTION
  Mark: an execution trace through a small Agentflow graph. Dark slate tile; four nodes in a diamond; the executed path
  (left -> top -> right) is bright and ends in the accent node, the unvisited branch (bottom) is dim. At 24 px and below
  the dim branch is dropped and strokes are heavier so the mark stays legible. 256-unit design grid.
  The same geometry (small variant) is drawn as a vector in the title bar (MainWindow.xaml, "AppMark").

.PARAMETER PreviewFolder
  Optional folder for PNG previews of every icon size (review only, not committed).
#>
[CmdletBinding()]
param(
    [string]$PreviewFolder
)

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) '..'))
$iconPath = Join-Path $repo 'src\FlowiseTrace.App\Assets\FlowiseTrace.ico'
Add-Type -AssemblyName System.Drawing

$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256
$Tile1 = '#26344F'; $Tile2 = '#121A2B'; $Rim = '#3A4966'
$Edge = '#8CD2FF'; $Dim = '#4A5C7E'; $Node = '#F2F6FA'; $Accent = '#3DB8F5'

function ConvertTo-Color([string]$hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }
function New-RoundedRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function Get-Geometry([int]$size) {
    if ($size -le 24) {
        # Small: three nodes, executed path only.
        return @{
            Nodes = @(@{ X = 62; Y = 156; R = 30; Color = $Node }, @{ X = 128; Y = 92; R = 30; Color = $Node }, @{ X = 194; Y = 156; R = 34; Color = $Accent })
            Active = @(@(62, 156, 128, 92), @(128, 92, 194, 156)); ActiveWidth = 24
            Dimmed = @(); DimWidth = 0
        }
    }
    return @{
        Nodes = @(
            @{ X = 128; Y = 186; R = 17; Color = $Dim },
            @{ X = 66; Y = 128; R = 22; Color = $Node },
            @{ X = 128; Y = 70; R = 22; Color = $Node },
            @{ X = 190; Y = 128; R = 26; Color = $Accent })
        Active = @(@(66, 128, 128, 70), @(128, 70, 190, 128)); ActiveWidth = 15
        Dimmed = @(@(66, 128, 128, 186), @(128, 186, 190, 128)); DimWidth = 11
    }
}

function Draw-Mark([System.Drawing.Graphics]$g, [single]$x0, [single]$y0, [single]$px, [int]$metricsSize) {
    $k = $px / 256.0
    $geo = Get-Geometry $metricsSize
    $margin = [single](8 * $k); $tile = [single](240 * $k)
    $rect = New-Object System.Drawing.RectangleF(($x0 + $margin), ($y0 + $margin), $tile, $tile)
    $path = New-RoundedRect ($x0 + $margin) ($y0 + $margin) $tile $tile ([single](56 * $k))
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, (ConvertTo-Color $Tile1), (ConvertTo-Color $Tile2), [single]45)
    $g.FillPath($brush, $path)
    $rim = New-Object System.Drawing.Pen((ConvertTo-Color $Rim), [single][Math]::Max(1.0, 4 * $k))
    $g.DrawPath($rim, $path)
    $rim.Dispose()

    foreach ($set in @(@{ Lines = $geo.Dimmed; Color = $Dim; Width = $geo.DimWidth }, @{ Lines = $geo.Active; Color = $Edge; Width = $geo.ActiveWidth })) {
        if ($set.Lines.Count -eq 0) { continue }
        $pen = New-Object System.Drawing.Pen((ConvertTo-Color $set.Color), [single]($set.Width * $k))
        $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round; $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        foreach ($l in $set.Lines) {
            $g.DrawLine($pen, [single]($x0 + $l[0] * $k), [single]($y0 + $l[1] * $k), [single]($x0 + $l[2] * $k), [single]($y0 + $l[3] * $k))
        }
        $pen.Dispose()
    }

    foreach ($n in $geo.Nodes) {
        $r = [single]($n.R * $k)
        $b = New-Object System.Drawing.SolidBrush((ConvertTo-Color $n.Color))
        $g.FillEllipse($b, [single]($x0 + $n.X * $k - $r), [single]($y0 + $n.Y * $k - $r), 2 * $r, 2 * $r)
        $b.Dispose()
    }
    $brush.Dispose(); $path.Dispose()
}

function New-Canvas([int]$w, [int]$h) {
    $bmp = New-Object System.Drawing.Bitmap($w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    return @{ Bitmap = $bmp; Graphics = $g }
}

$frames = foreach ($size in $sizes) {
    $c = New-Canvas $size $size
    Draw-Mark $c.Graphics 0 0 $size $size
    $ms = New-Object System.IO.MemoryStream
    $c.Bitmap.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($PreviewFolder) {
        New-Item -ItemType Directory -Force $PreviewFolder | Out-Null
        $c.Bitmap.Save((Join-Path $PreviewFolder "icon-$size.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    }
    $c.Graphics.Dispose(); $c.Bitmap.Dispose()
    [pscustomobject]@{ Size = $size; Bytes = $ms.ToArray() }
}

# ICO container with PNG-compressed frames (supported by Windows Vista and later and by the resource compiler).
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter($out)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $side = if ($f.Size -ge 256) { 0 } else { $f.Size }
    $w.Write([byte]$side); $w.Write([byte]$side); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$f.Bytes.Length); $w.Write([uint32]$offset)
    $offset += $f.Bytes.Length
}
foreach ($f in $frames) { $w.Write($f.Bytes) }
$w.Flush()
New-Item -ItemType Directory -Force (Split-Path -Parent $iconPath) | Out-Null
[System.IO.File]::WriteAllBytes($iconPath, $out.ToArray())
Write-Output "Wrote $iconPath ($($out.Length) bytes, sizes: $($sizes -join ', '))"

if ($PreviewFolder) {
    # Contact sheet: every size at 1:1 on light and dark backgrounds.
    $sheet = New-Canvas 760 140
    $sheet.Graphics.FillRectangle((New-Object System.Drawing.SolidBrush((ConvertTo-Color '#F3F3F3'))), 0, 0, 760, 70)
    $sheet.Graphics.FillRectangle((New-Object System.Drawing.SolidBrush((ConvertTo-Color '#202020'))), 0, 70, 760, 70)
    $x = 8
    foreach ($size in 16, 20, 24, 32, 40, 48, 64) {
        foreach ($row in 0, 1) {
            $tmp = New-Canvas $size $size
            Draw-Mark $tmp.Graphics 0 0 $size $size
            $sheet.Graphics.DrawImageUnscaled($tmp.Bitmap, $x, [int](3 + $row * 70))
            $tmp.Graphics.Dispose(); $tmp.Bitmap.Dispose()
        }
        $x += $size + 16
    }
    $big = New-Canvas 256 256; Draw-Mark $big.Graphics 0 0 256 256
    $sheet.Bitmap.Save((Join-Path $PreviewFolder 'sheet.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    $big.Bitmap.Save((Join-Path $PreviewFolder 'icon-256-preview.png'), [System.Drawing.Imaging.ImageFormat]::Png)
}
