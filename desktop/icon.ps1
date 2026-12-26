param([string]$Path)
Add-Type -AssemblyName System.Drawing
$stream=[IO.File]::Create($Path)
$writer=[IO.BinaryWriter]::new($stream)
try {
    $sizes=16,24,32,48,64,128
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset=6+16*$sizes.Count
    foreach($size in $sizes){
        $bitmap=[Drawing.Bitmap]::new($size,$size)
        $g=[Drawing.Graphics]::FromImage($bitmap)
        $g.SmoothingMode='AntiAlias'
        $g.ScaleTransform(($size/36),($size/36))
        $bg=[Drawing.Drawing2D.GraphicsPath]::new()
        $bg.AddArc(0,0,20,20,180,90)
        $bg.AddArc(16,0,20,20,270,90)
        $bg.AddArc(16,16,20,20,0,90)
        $bg.AddArc(0,16,20,20,90,90)
        $bg.CloseFigure()
        $brush=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#087A70'))
        $g.FillPath($brush,$bg)
        $pen=[Drawing.Pen]::new([Drawing.Color]::White,2.4)
        $pen.LineJoin='Round'
        $g.DrawLines($pen,[Drawing.Point[]]@('6,14','18,8','30,14','18,20','6,14','18,8'))
        $g.DrawLines($pen,[Drawing.Point[]]@('6,20','18,26','30,20'))
        $png=[IO.MemoryStream]::new()
        $bitmap.Save($png,[Drawing.Imaging.ImageFormat]::Png)
        $writer.Write([byte]$size)
        $writer.Write([byte]$size)
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$png.Length)
        $writer.Write([uint32]$offset)
        $next=$stream.Position
        $stream.Position=$offset
        $writer.Write($png.ToArray())
        $offset=$stream.Position
        $stream.Position=$next
        foreach($obj in @($png,$pen,$brush,$bg,$g,$bitmap)){$obj.Dispose()}
    }
} finally {$writer.Dispose()}
