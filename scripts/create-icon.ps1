Add-Type -AssemblyName System.Drawing
$projectRoot = Split-Path -Parent $PSScriptRoot
$buildDirectory = Join-Path $projectRoot 'build'
New-Item -ItemType Directory -Path $buildDirectory -Force | Out-Null
$sizes = @(16, 24, 32, 48, 64, 128, 256)
$images = @()
foreach ($iconSize in $sizes) {
    $bitmap = [System.Drawing.Bitmap]::new($iconSize, $iconSize)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.ScaleTransform($iconSize / 256.0, $iconSize / 256.0)
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $path.AddArc(0, 0, 72, 72, 180, 90)
    $path.AddArc(184, 0, 72, 72, 270, 90)
    $path.AddArc(184, 184, 72, 72, 0, 90)
    $path.AddArc(0, 184, 72, 72, 90, 90)
    $path.CloseFigure()
    $backgroundBrush = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#e7efdc'))
    $darkBrush = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#465c36'))
    $lightBrush = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#9cbb7e'))
    $graphics.FillPath($backgroundBrush, $path)
    $graphics.FillPolygon($darkBrush, [System.Drawing.PointF[]]@([System.Drawing.PointF]::new(62,63),[System.Drawing.PointF]::new(95,63),[System.Drawing.PointF]::new(191,193),[System.Drawing.PointF]::new(154,193)))
    $graphics.FillPolygon($darkBrush, [System.Drawing.PointF[]]@([System.Drawing.PointF]::new(160,63),[System.Drawing.PointF]::new(195,63),[System.Drawing.PointF]::new(95,193),[System.Drawing.PointF]::new(60,193)))
    $graphics.FillPolygon($lightBrush, [System.Drawing.PointF[]]@([System.Drawing.PointF]::new(148,163),[System.Drawing.PointF]::new(170,145),[System.Drawing.PointF]::new(205,193),[System.Drawing.PointF]::new(170,193)))
    $stream = [System.IO.MemoryStream]::new()
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $images += ,$stream.ToArray()
    if ($iconSize -eq 256) { $bitmap.Save((Join-Path $buildDirectory 'icon.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $stream.Dispose(); $graphics.Dispose(); $bitmap.Dispose(); $path.Dispose()
    $backgroundBrush.Dispose(); $darkBrush.Dispose(); $lightBrush.Dispose()
}
$output = [System.IO.File]::Create((Join-Path $buildDirectory 'icon.ico'))
$writer = [System.IO.BinaryWriter]::new($output)
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dimension = if ($sizes[$i] -eq 256) { 0 } else { $sizes[$i] }
    $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
    $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image) }
$writer.Dispose()
Write-Output 'Created build/icon.ico and build/icon.png'
