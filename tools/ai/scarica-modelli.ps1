# Downloads the AI models too large for the repository (GitHub refuses files over 100 MB) into
# src\ScanGearTwo.AI\Models, from the release that holds them, and checks their SHA-256.
# Models already there with the right hash are left alone. The small models are in the repository.
# Uso: powershell -File tools\ai\scarica-modelli.ps1
$ErrorActionPreference = 'Stop'
$models = Join-Path (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path))) 'src\ScanGearTwo.AI\Models'
$release = 'https://github.com/andrewdotexs/ScanGearTwo/releases/download/modelli-1'
$files = @{
    # DDColor tiny (Apache-2.0), converted by tools\ai\convert_ddcolor.py.
    'ddcolor-tiny.onnx' = '326dc216473025ccf5e5d21ce69b869eb5b75e8895e976a7554819c31da56345'
}
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
foreach ($name in $files.Keys) {
    $path = Join-Path $models $name
    if ((Test-Path $path) -and (Get-FileHash $path -Algorithm SHA256).Hash -eq $files[$name]) {
        "$name già presente"
        continue
    }
    "Scarico $name…"
    $part = "$path.part"
    Invoke-WebRequest "$release/$name" -OutFile $part -UseBasicParsing
    $hash = (Get-FileHash $part -Algorithm SHA256).Hash
    if ($hash -ne $files[$name]) {
        Remove-Item $part
        throw "$name scaricato ma con SHA-256 diverso ($hash): file non usato."
    }
    Move-Item $part $path -Force
    "$name scaricato e verificato"
}
