# Gera Assets\rq.ico: monograma próprio "RQ", sem usar a marca do jogo.
param([string]$Out = (Join-Path $PSScriptRoot '..\src\RQRouteOptimizer.App\Assets\rq.ico'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$images = foreach ($s in 16, 24, 32, 48, 64, 128, 256) {
    $b = New-Object Drawing.Bitmap $s, $s
    $g = [Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $r = [int][Math]::Max(4, $s * 0.46); $p = New-Object Drawing.Drawing2D.GraphicsPath
    $m = $s - 1
    $p.AddArc(0, 0, $r, $r, 180, 90); $p.AddArc($m - $r, 0, $r, $r, 270, 90)
    $p.AddArc($m - $r, $m - $r, $r, $r, 0, 90); $p.AddArc(0, $m - $r, $r, $r, 90, 90); $p.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#EAC17E'))), $p)
    $f = New-Object Drawing.Font 'Segoe UI', ([single]($s * 0.44)), ([Drawing.FontStyle]::Bold), ([Drawing.GraphicsUnit]::Pixel)
    $fmt = New-Object Drawing.StringFormat ([Drawing.StringFormat]::GenericTypographic); $fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
    $g.DrawString('RQ', $f, (New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#2A2318'))), (New-Object Drawing.RectangleF 0, 0, $s, $s), $fmt)
    $g.Dispose(); $ms = New-Object IO.MemoryStream; $b.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
    , @($s, $ms.ToArray())
}
$o = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $o
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$images.Count); $offset = 6 + 16 * $images.Count
foreach ($i in $images) {
    $d = [byte]($i[0] % 256); $w.Write($d); $w.Write($d); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$i[1].Length); $w.Write([uint32]$offset); $offset += $i[1].Length
}
foreach ($i in $images) { $w.Write([byte[]]$i[1]) }
[IO.File]::WriteAllBytes([IO.Path]::GetFullPath($Out), $o.ToArray())
