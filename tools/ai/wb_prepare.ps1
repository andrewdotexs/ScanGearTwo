# Decodes the pictures wb_fetch.py fetched, with Windows, each scaled to 128 x 128 (the shape changes a little: it does
# not matter for the colours), into one file of BGR bytes, 49 152 per picture, for wb_train.py.
#
#   powershell -File tools\ai\wb_prepare.ps1 -Source tools\ai-data\wb\jpg -Out tools\ai-data\wb\foto-128.bgr
param([string]$Source, [string]$Out)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase
$size = 128
$px = [byte[]]::new($size * $size * 3)
$file = [IO.File]::Create($Out)
$n = 0
try {
  foreach ($f in Get-ChildItem $Source -Filter *.jpg | Sort-Object Name) {
    try {
      $s = [IO.File]::OpenRead($f.FullName)
      try { $frame = [Windows.Media.Imaging.BitmapDecoder]::Create($s, 'None', 'OnLoad').Frames[0] } finally { $s.Close() }
      $scale = New-Object Windows.Media.ScaleTransform(($size / $frame.PixelWidth), ($size / $frame.PixelHeight))
      $small = New-Object Windows.Media.Imaging.TransformedBitmap($frame, $scale)
      $bgr = New-Object Windows.Media.Imaging.FormatConvertedBitmap($small, [Windows.Media.PixelFormats]::Bgr24, $null, 0)
      if ($bgr.PixelWidth -ne $size -or $bgr.PixelHeight -ne $size) { continue }
      $bgr.CopyPixels($px, $size * 3, 0)
      $file.Write($px, 0, $px.Length)
      $n++
    } catch { Write-Warning "$($f.Name): $($_.Exception.Message)" }
  }
} finally { $file.Close() }
"$n foto"
