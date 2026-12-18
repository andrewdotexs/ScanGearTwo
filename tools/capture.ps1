# Captures all USB traffic on one USBPcap root hub until a stop file appears.
# Run elevated: USBPcap needs admin. Stop by creating the stop file (no admin needed).
param(
    [string]$Hub = '\\.\USBPcap2',
    [string]$Out = "$PSScriptRoot\..\captures\capture.pcap",
    [string]$StopFile = "$PSScriptRoot\..\captures\STOP",
    # 65535 cuts the last 28 bytes of every 64 KiB bulk transfer (USBPcap header included in the frame).
    [int]$Snaplen = 262144
)

$Out = [IO.Path]::GetFullPath($Out)
$StopFile = [IO.Path]::GetFullPath($StopFile)
New-Item -ItemType Directory -Force -Path (Split-Path $Out) | Out-Null
if (Test-Path $StopFile) { Remove-Item $StopFile }

# -A: also capture devices that (re)connect, so a power cycle of the scanner is recorded.
$p = Start-Process -FilePath 'C:\Program Files\USBPcap\USBPcapCMD.exe' `
    -ArgumentList '-d', $Hub, '-A', '-s', $Snaplen, '-b', '8388608', '-o', "`"$Out`"" `
    -WindowStyle Hidden -PassThru

while (-not $p.HasExited -and -not (Test-Path $StopFile)) { Start-Sleep -Milliseconds 500 }
if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
Remove-Item $StopFile -ErrorAction SilentlyContinue
