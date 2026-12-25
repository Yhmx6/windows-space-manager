$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
$path = Join-Path $PSScriptRoot 'SpaceManager\Assets'
if(-not (Test-Path -LiteralPath $path)){New-Item -ItemType Directory -Path $path|Out-Null}
function New-RoundedPanel([single]$x,[single]$y,[single]$width,[single]$height,[single]$radius){
   $shape=New-Object System.Drawing.Drawing2D.GraphicsPath
   $d=$radius*2
   $shape.AddArc($x,$y,$d,$d,180,90)
   $shape.AddArc(($x+$width-$d),$y,$d,$d,270,90)
   $shape.AddArc(($x+$width-$d),($y+$height-$d),$d,$d,0,90)
   $shape.AddArc($x,($y+$height-$d),$d,$d,90,90)
   $shape.CloseFigure()
   return $shape
}
function New-AppLayer([int]$size){
   $bmp=New-Object Drawing.Bitmap($size,$size,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
   $g=[Drawing.Graphics]::FromImage($bmp)
   $g.SmoothingMode=[Drawing.Drawing2D.SmoothingMode]::AntiAlias
   $g.PixelOffsetMode=[Drawing.Drawing2D.PixelOffsetMode]::Half
   $g.Clear([Drawing.Color]::Transparent)
   $g.ScaleTransform(($size/256.0),($size/256.0))
   $back=New-RoundedPanel 6 6 244 244 58
   $grad=New-Object Drawing.Drawing2D.LinearGradientBrush([Drawing.Point]::new(20,15),[Drawing.Point]::new(220,260),[Drawing.ColorTranslator]::FromHtml('#148779'),[Drawing.ColorTranslator]::FromHtml('#104449'))
   $g.FillPath($grad,$back)
   foreach($part in @(@(49,52,69,153,15,'#ECFCF3'),@(136,52,71,64,15,'#84E0C2'),@(136,133,71,72,15,'#FFCB7B'))){
      $brush=New-Object Drawing.SolidBrush([Drawing.ColorTranslator]::FromHtml($part[5]))
      $piece=New-RoundedPanel $part[0] $part[1] $part[2] $part[3] $part[4]
      $g.FillPath($brush,$piece)
      $brush.Dispose()
      $piece.Dispose()
   }
   $back.Dispose();$grad.Dispose()
   $g.Dispose()
   $stream=New-Object IO.MemoryStream
   $bmp.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
   $bytes=$stream.ToArray()
   $bmp.Dispose();$stream.Dispose()
   return ,$bytes
}
$sizes=@(16,24,32,48,64,128,256)
$images=@()
foreach($n in $sizes){$images+=,(New-AppLayer $n)}
[IO.File]::WriteAllBytes((Join-Path $path 'Mark.png'),$images[5])
$fs=[IO.File]::Open((Join-Path $path 'App.ico'),[IO.FileMode]::Create)
$wr=New-Object IO.BinaryWriter($fs)
try{
 $wr.Write([uint16]0);$wr.Write([uint16]1);$wr.Write([uint16]$sizes.Count)
 $pos=6+16*$sizes.Count
 for($i=0;$i -lt $sizes.Count;$i++){
  $n=$sizes[$i]%256
  $wr.Write([byte]$n);$wr.Write([byte]$n);$wr.Write([uint16]0);$wr.Write([uint16]1);$wr.Write([uint16]32)
  $wr.Write([uint32]$images[$i].Length);$wr.Write([uint32]$pos)
  $pos+=$images[$i].Length
 }
 foreach($img in $images){$wr.Write([byte[]]$img)}
}finally{$wr.Dispose();$fs.Dispose()}
