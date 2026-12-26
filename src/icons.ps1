# Draws pulse.ico (app) and folder.ico (folder) from code. Needs nothing but Windows.
param([string]$Out = (Split-Path $PSScriptRoot))
Add-Type -AssemblyName System.Drawing

function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc(($x + $w - $d), $y, $d, $d, 270, 90)
    $p.AddArc(($x + $w - $d), ($y + $h - $d), $d, $d, 0, 90)
    $p.AddArc($x, ($y + $h - $d), $d, $d, 90, 90)
    $p.CloseFigure()
    return , $p
}
function New-Brush([string]$hex) { New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml($hex)) }
function New-RoundPen([string]$hex, [float]$w) {
    $p = New-Object System.Drawing.Pen ([System.Drawing.ColorTranslator]::FromHtml($hex)), $w
    $p.StartCap = 'Round'; $p.EndCap = 'Round'; $p.LineJoin = 'Round'
    return $p
}
# Everything is drawn on a 256 grid and scaled to the wanted size.
function Add-Pulse($g, [float]$cx, [float]$cy, [float]$s, [string]$hex, [float]$w) {
    $pts = @(-70, 0, -36, 0, -14, -52, 16, 52, 38, 0, 70, 0)
    $list = for ($i = 0; $i -lt $pts.Count; $i += 2) { New-Object System.Drawing.PointF ($cx + $s * $pts[$i]), ($cy + $s * $pts[$i + 1]) }
    $g.DrawLines((New-RoundPen $hex $w), [System.Drawing.PointF[]]$list)
}
function Save-Icon([string]$file, [scriptblock]$draw) {
    $images = foreach ($size in 16, 24, 32, 48, 64, 256) {
        $bmp = New-Object System.Drawing.Bitmap $size, $size
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = 'AntiAlias'
        $g.ScaleTransform(($size / 256), ($size / 256))
        & $draw $g ($size -le 32)
        $g.Dispose()
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        [pscustomobject]@{ Size = $size; Bytes = $ms.ToArray() }
    }
    # Windows refuses to overwrite hidden files, so replace the old one and hide the new one.
    if (Test-Path $file) { Remove-Item $file -Force -Confirm:$false }
    $w = New-Object System.IO.BinaryWriter ([System.IO.File]::Create($file))
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$images.Count)
    $offset = 6 + 16 * $images.Count
    foreach ($i in $images) {
        $w.Write([byte]($i.Size % 256)); $w.Write([byte]($i.Size % 256)); $w.Write([uint16]0)
        $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$i.Bytes.Length); $w.Write([uint32]$offset)
        $offset += $i.Bytes.Length
    }
    foreach ($i in $images) { $w.Write([byte[]]$i.Bytes) }
    $w.Close()
    (Get-Item $file).Attributes = 'Hidden, Archive'
}

Save-Icon (Join-Path $Out 'pulse.ico') {
    param($g, $small)
    $g.FillPath((New-Brush '#15181B'), (New-RoundRect 8 8 240 240 54))
    if (-not $small) {
        $g.DrawArc((New-RoundPen '#343B41' 14), 40, 44, 176, 176, 135, 270)
        $g.DrawArc((New-RoundPen '#FF7A1A' 14), 40, 44, 176, 176, 135, 190)
        Add-Pulse $g 128 134 0.78 '#F2F0EB' 15
    } else { Add-Pulse $g 128 128 1.3 '#FF7A1A' 30 }
}

Save-Icon (Join-Path $Out 'folder.ico') {
    param($g, $small)
    $g.FillPath((New-Brush '#C9540A'), (New-RoundRect 12 36 118 90 18))
    $g.FillPath((New-Brush '#C9540A'), (New-RoundRect 12 58 232 162 18))
    $g.FillPath((New-Brush '#FF7A1A'), (New-RoundRect 12 84 232 138 18))
    if ($small) { Add-Pulse $g 128 153 1.05 '#15181B' 28 } else { Add-Pulse $g 128 153 0.95 '#15181B' 17 }
}
