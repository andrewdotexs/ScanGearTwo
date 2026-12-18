# Builds dist\ScanGearTwo-Setup-<version>.exe, the installer for Windows 10 and 11 x64.
#  1. The app (with ScanGearTwo Tasti and the AI models) and sg2, in Release.
#  2. Their files, without symbols and debug builds, in obj\setup\stage; never a Canon file: the installer takes
#     CNQL3203.DLL from Canon's package on the user's PC.
#  3. ScanGearTwo.Setup without a payload, as stage\Uninstall.exe.
#  4. stage zipped into obj\setup\payload.zip, and ScanGearTwo.Setup built again with it embedded.
$ErrorActionPreference = 'Stop'
$src = Split-Path $PSScriptRoot
$root = Split-Path $src
$work = Join-Path $root 'obj\setup'
$stage = Join-Path $work 'stage'
$dist = Join-Path $root 'dist'
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Build([string]$project, [string[]]$more = @()) {
    & dotnet build (Join-Path $src $project) -c Release -p:Platform=x64 --no-incremental -v:q -nologo @more
    if ($LASTEXITCODE) { throw "compilazione di $project non riuscita" }
}

if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory $stage, $dist -Force | Out-Null

# The models too large for the repository, so the installer always carries all of them.
& (Join-Path $root 'tools\ai\scarica-modelli.ps1')

Build 'ScanGearTwo.App\ScanGearTwo.App.csproj'
Build 'ScanGearTwo.Cli\ScanGearTwo.Cli.csproj'
$skip = '\.(pdb|lib|xml)$|^DirectML\.Debug\.'
foreach ($dir in 'ScanGearTwo.App', 'ScanGearTwo.Cli') {
    $out = Join-Path $src "$dir\bin\x64\Release\net48"
    Get-ChildItem $out -Recurse -File | Where-Object { $_.Name -notmatch $skip } | ForEach-Object {
        $target = Join-Path $stage $_.FullName.Substring($out.Length + 1)
        if (-not (Test-Path $target)) {
            New-Item -ItemType Directory (Split-Path $target) -Force | Out-Null
            Copy-Item $_.FullName $target
        }
    }
}
$canon = Get-ChildItem $stage -Recurse -File | Where-Object { $_.Name -match '^CNQ|^CNQF|\.cal$|\.shd$' }
if ($canon) { throw "file Canon nel pacchetto: $($canon.Name -join ', ')" }

Build 'ScanGearTwo.Setup\ScanGearTwo.Setup.csproj'
$setupOut = Join-Path $src 'ScanGearTwo.Setup\bin\x64\Release\net48'
Copy-Item (Join-Path $setupOut 'ScanGearTwo.Setup.exe') (Join-Path $stage 'Uninstall.exe')
Copy-Item (Join-Path $setupOut 'ScanGearTwo.Setup.exe.config') (Join-Path $stage 'Uninstall.exe.config')

$payload = Join-Path $work 'payload.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $payload, [IO.Compression.CompressionLevel]::Optimal, $false)
Build 'ScanGearTwo.Setup\ScanGearTwo.Setup.csproj' @("-p:Payload=$payload")
$version = (Get-Item (Join-Path $setupOut 'ScanGearTwo.Setup.exe')).VersionInfo.ProductVersion -replace '\+.*$', ''
$exe = Join-Path $dist "ScanGearTwo-Setup-$version.exe"
Copy-Item (Join-Path $setupOut 'ScanGearTwo.Setup.exe') $exe -Force
Get-Item $exe | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
