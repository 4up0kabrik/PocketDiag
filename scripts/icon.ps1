# Original PocketDiag pulse mark. Render each size on a transparent canvas.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
$sizes=16,20,24,32,40,48,64,128,256
$binary=[IO.BinaryWriter]::new([IO.MemoryStream]::new())
$binary.Write([uint16]0)
$binary.Write([uint16]1)
$binary.Write([uint16]$sizes.Count)
$offset=6+16*$sizes.Count
$images=[Collections.Generic.List[byte[]]]::new()
foreach($size in $sizes) {
    $bmp=[Drawing.Bitmap]::new($size,$size)
    $g=[Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode='AntiAlias'
    $g.ScaleTransform($size/64.0,$size/64.0)
    $box=[Drawing.Drawing2D.GraphicsPath]::new()
    $box.AddArc(1,1,28,28,180,90)
    $box.AddArc(35,1,28,28,270,90)
    $box.AddArc(35,35,28,28,0,90)
    $box.AddArc(1,35,28,28,90,90)
    $box.CloseFigure()
    $gradient=[Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Point]::new(10,0),[Drawing.Point]::new(54,64),[Drawing.Color]::FromArgb(31,69,92),[Drawing.Color]::FromArgb(11,32,53))
    $g.FillPath($gradient,$box)
    $pen=[Drawing.Pen]::new([Drawing.Color]::FromArgb(93,242,202),5.5)
    $pen.LineJoin='Round'
    $pen.StartCap='Round'
    $pen.EndCap='Round'
    $points=[Drawing.Point[]]@([Drawing.Point]::new(9,34),[Drawing.Point]::new(20,34),[Drawing.Point]::new(27,15),[Drawing.Point]::new(36,49),[Drawing.Point]::new(43,30),[Drawing.Point]::new(54,30))
    $g.DrawLines($pen,$points)
    $g.FillEllipse([Drawing.Brushes]::White,49,25,10,10)
    $stream=[IO.MemoryStream]::new()
    $bmp.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
    $bytes=$stream.ToArray()
    $images.Add($bytes)
    $binary.Write([byte]($size%256))
    $binary.Write([byte]($size%256))
    $binary.Write([uint16]0)
    $binary.Write([uint16]1)
    $binary.Write([uint16]32)
    $binary.Write([uint32]$bytes.Length)
    $binary.Write([uint32]$offset)
    $offset+=$bytes.Length
    foreach($item in $stream,$pen,$gradient,$box,$g,$bmp) {$item.Dispose()}
}
foreach($bytes in $images) {$binary.Write($bytes)}
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot '..\src\PocketDiag.Recovery\PocketDiag.ico'),$binary.BaseStream.ToArray())
$binary.Dispose()
