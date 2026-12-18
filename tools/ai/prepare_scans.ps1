# First half of preparing scans for dust_train.py: decodes TIFF (16 bit) and JPEG with Windows and writes their pixels
# raw, as they are: NAME_WxH.rgb48 (RGB, 16 bit little endian) or NAME_WxH.bgr24. prepare_scans.py does the rest.
#
#   powershell -File tools\ai\prepare_scans.ps1 -Source learn\diapo -Out tools\ai-data\grezzi\diapo
param([string]$Source, [string]$Out)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase
New-Item -ItemType Directory -Force $Out | Out-Null
foreach ($f in Get-ChildItem $Source -File | Where-Object { $_.Extension -match '^\.(tif|tiff|jpg|jpeg)$' }) {
  $s = [IO.File]::OpenRead($f.FullName)
  try { $frame = [Windows.Media.Imaging.BitmapDecoder]::Create($s, 'PreservePixelFormat', 'OnLoad').Frames[0] } finally { $s.Close() }
  $w = $frame.PixelWidth; $h = $frame.PixelHeight
  if ($frame.Format -eq [Windows.Media.PixelFormats]::Rgb48) {
    $px = [byte[]]::new($w * $h * 6); $frame.CopyPixels($px, $w * 6, 0); $ext = 'rgb48'
  } else {
    $conv = New-Object Windows.Media.Imaging.FormatConvertedBitmap($frame, [Windows.Media.PixelFormats]::Bgr24, $null, 0)
    $px = [byte[]]::new($w * $h * 3); $conv.CopyPixels($px, $w * 3, 0); $ext = 'bgr24'
  }
  $name = "$($f.BaseName)_${w}x${h}.$ext"
  [IO.File]::WriteAllBytes((Join-Path $Out $name), $px)
  $name
}
