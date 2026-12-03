param([string]$Source, [string]$Output)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
if (!$Source) { $Source = Join-Path $PSScriptRoot 'Logo.original.png' }
if (!$Output) { $Output = Join-Path $PSScriptRoot 'StartupManager.ico' }
$image = [Drawing.Bitmap]::new($Source)
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$frames = [Collections.Generic.List[byte[]]]::new()
try {
    # Fit the reference inside the native icon's square viewport.
    $left=$image.Width
    $top=$image.Height
    $right=0
    $bottom=0
    for($y=0;$y -lt $image.Height;$y+=4) {
        for($x=0;$x -lt $image.Width;$x+=4) {
            $pixel=$image.GetPixel($x,$y)
            $max=[Math]::Max($pixel.R,[Math]::Max($pixel.G,$pixel.B))
            $min=[Math]::Min($pixel.R,[Math]::Min($pixel.G,$pixel.B))
            if($pixel.A -gt 100 -and $max-$min -gt 20) {
                if($x -lt $left){$left=$x}
                if($y -lt $top){$top=$y}
                if($x -gt $right){$right=$x}
                if($y -gt $bottom){$bottom=$y}
            }
        }
    }
    if($right -le $left -or $bottom -le $top){throw 'Could not locate the supplied mark.'}
    $width=$right-$left+4
    $height=$bottom-$top+4
    $edge=[Math]::Min([Math]::Min($image.Width,$image.Height),[Math]::Ceiling([Math]::Max($width,$height)*1.17))
    $cropX=[Math]::Max(0,[Math]::Min($image.Width-$edge,[Math]::Floor($left+($width-$edge)/2)))
    $cropY=[Math]::Max(0,[Math]::Min($image.Height-$edge,[Math]::Floor($top+($height-$edge)/2)))
    foreach($size in $sizes) {
        # Render at a higher resolution before scaling to keep small icon edges soft.
        $resolution=[Math]::Max(128,$size)
        $surface=[Drawing.Bitmap]::new($resolution,$resolution,[Drawing.Imaging.PixelFormat]::Format32bppPArgb)
        $final=[Drawing.Bitmap]::new($size,$size,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $drawing=[Drawing.Graphics]::FromImage($surface)
        $scaler=[Drawing.Graphics]::FromImage($final)
        $clip=[Drawing.Drawing2D.GraphicsPath]::new()
        $memory=[IO.MemoryStream]::new()
        try {
            $drawing.Clear([Drawing.Color]::Transparent)
            $drawing.SmoothingMode=[Drawing.Drawing2D.SmoothingMode]::AntiAlias
            $drawing.InterpolationMode=[Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $drawing.ScaleTransform($resolution/64.0,$resolution/64.0)
            $clip.AddArc(1,1,20,20,180,90)
            $clip.AddArc(43,1,20,20,270,90)
            $clip.AddArc(43,43,20,20,0,90)
            $clip.AddArc(1,43,20,20,90,90)
            $clip.CloseFigure()
            $drawing.SetClip($clip)
            $drawing.DrawImage($image,[Drawing.Rectangle]::new(1,1,62,62),[int]$cropX,[int]$cropY,[int]$edge,[int]$edge,[Drawing.GraphicsUnit]::Pixel)
            $scaler.InterpolationMode=[Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $scaler.PixelOffsetMode=[Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $scaler.DrawImage($surface,0,0,$size,$size)
            $final.Save($memory,[Drawing.Imaging.ImageFormat]::Png)
            $frames.Add($memory.ToArray())
        } finally {
            foreach($resource in @($memory,$clip,$scaler,$drawing,$final,$surface)){$resource.Dispose()}
        }
    }
} finally { $image.Dispose() }
$writer=[IO.BinaryWriter]::new([IO.File]::Create($Output))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$frames.Count)
    $offset=6+16*$frames.Count
    for($i=0;$i -lt $frames.Count;$i++) {
        $dimension=$sizes[$i]%256
        $writer.Write([byte]$dimension)
        $writer.Write([byte]$dimension)
        $writer.Write([byte]0)
        $writer.Write([byte]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$frames[$i].Length)
        $writer.Write([uint32]$offset)
        $offset+=$frames[$i].Length
    }
    foreach($frame in $frames){$writer.Write([byte[]]$frame)}
} finally { $writer.Dispose() }
