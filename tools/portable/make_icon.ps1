# Original code-drawn radio symbol. No external artwork or font dependency.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
$projectRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$assetRoot=Join-Path $projectRoot 'src/TruckRadio.Desktop/Assets'
[IO.Directory]::CreateDirectory($assetRoot)|Out-Null
$frames=@()
foreach($size in @(16,24,32,48,64,128,256)) {
    $bitmap=[Drawing.Bitmap]::new($size,$size)
    $graphics=[Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode=[Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.ScaleTransform($size/256.0,$size/256.0)
    $ink=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#182632'))
    $white=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#F6F3EB'))
    $orange=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#F7A541'))
    $pen=[Drawing.Pen]::new($orange,12)
    $pen.StartCap=$pen.EndCap=[Drawing.Drawing2D.LineCap]::Round
    $graphics.FillRectangle($ink,8,8,240,240)
    $graphics.DrawLine($pen,66,78,164,32)
    $graphics.FillRectangle($white,34,78,188,142)
    $graphics.FillRectangle($ink,54,98,148,38)
    $graphics.FillRectangle($orange,70,113,92,8)
    foreach($y in @(156,174,192)){$graphics.FillRectangle($ink,54,$y,76,7)}
    $graphics.FillEllipse($ink,154,152,48,48)
    $graphics.FillEllipse($orange,166,164,24,24)
    $memory=[IO.MemoryStream]::new();$bitmap.Save($memory,[Drawing.Imaging.ImageFormat]::Png)
    $frames+=,@{size=$size;bytes=$memory.ToArray()}
    if($size -eq 256){[IO.File]::WriteAllBytes((Join-Path $assetRoot 'TruckRadio-preview.png'),$memory.ToArray())}
    $memory.Dispose();$graphics.Dispose();$bitmap.Dispose();$ink.Dispose();$white.Dispose();$orange.Dispose();$pen.Dispose()
}
$stream=[IO.File]::Create((Join-Path $assetRoot 'TruckRadio.ico'));$writer=[IO.BinaryWriter]::new($stream)
try {
    $writer.Write([uint16]0);$writer.Write([uint16]1);$writer.Write([uint16]$frames.Count)
    $offset=6+16*$frames.Count
    foreach($frame in $frames) {
        $dimension=if($frame.size -eq 256){0}else{$frame.size}
        $writer.Write([byte]$dimension);$writer.Write([byte]$dimension);$writer.Write([byte]0);$writer.Write([byte]0)
        $writer.Write([uint16]1);$writer.Write([uint16]32);$writer.Write([uint32]$frame.bytes.Length);$writer.Write([uint32]$offset)
        $offset+=$frame.bytes.Length
    }
    foreach($frame in $frames){$writer.Write([byte[]]$frame.bytes)}
}finally{$writer.Dispose();$stream.Dispose()}
