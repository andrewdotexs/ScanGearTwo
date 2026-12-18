# Builds out\CanoScan4200F-Setup.exe and out\CanoScan4200F-Uninstall.exe from setup.cs. The setup
# program carries, zipped into a resource: the Canon driver package (vendor\extracted\setupsg), the lamp
# proxy (tools\lld_proxy\CNQL3203.DLL, build it first with its build.ps1) and tools\CNQL3203.ini, NAPS2
# (the App folder of vendor\naps2\naps2-8.6.0-win-x64.zip), the launcher and the uninstaller.
# The setup program holds Canon binaries: personal use only, do not publish it.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$obj = Join-Path $PSScriptRoot 'obj'
$stage = Join-Path $obj 'stage'
$out = Join-Path $PSScriptRoot 'out'
if (Test-Path $obj) { Remove-Item $obj -Recurse -Force }
New-Item -ItemType Directory "$stage\driver", "$stage\proxy", $out -Force | Out-Null

function Invoke-Csc {
    & $csc /nologo /platform:x64 /optimize+ @args
    if ($LASTEXITCODE) { throw "csc failed" }
}

[IO.Compression.ZipFile]::ExtractToDirectory("$root\vendor\naps2\naps2-8.6.0-win-x64.zip", "$obj\naps2")

# NAPS2's icon, for the launcher, the setup programs and the shortcuts.
Invoke-Csc /target:exe "/out:$obj\icoextract.exe" icoextract.cs
& "$obj\icoextract.exe" "$obj\naps2\App\NAPS2.exe" "$obj\app.ico"
if ($LASTEXITCODE) { throw "icoextract failed ($LASTEXITCODE)" }

Invoke-Csc /target:winexe "/win32icon:$obj\app.ico" /r:System.Windows.Forms.dll "/out:$stage\CanoScan 4200F.exe" launcher.cs

$setupRefs = '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.ServiceProcess.dll',
    '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll'
Invoke-Csc /target:winexe /define:UNINSTALLER "/win32icon:$obj\app.ico" /win32manifest:setup.manifest @setupRefs `
    "/out:$out\CanoScan4200F-Uninstall.exe" setup.cs
Copy-Item "$out\CanoScan4200F-Uninstall.exe" "$stage\Uninstall.exe"

# The INF, its catalog and the folders it copies from; not Canon's own setup programs.
$driver = "$root\vendor\extracted\setupsg"
Copy-Item "$driver\CNQ4200.INF", "$driver\CNQ4200X.CAT" "$stage\driver"
Copy-Item "$driver\CNQ4200", "$driver\CNQSG86", "$driver\CNQ_X64" "$stage\driver" -Recurse
Copy-Item "$root\tools\lld_proxy\CNQL3203.DLL", "$root\tools\CNQL3203.ini" "$stage\proxy"
Copy-Item "$obj\naps2\App" "$stage\NAPS2" -Recurse

[IO.Compression.ZipFile]::CreateFromDirectory($stage, "$obj\payload.zip", [IO.Compression.CompressionLevel]::Optimal, $false)

Invoke-Csc /target:winexe "/win32icon:$obj\app.ico" /win32manifest:setup.manifest @setupRefs `
    "/resource:$obj\payload.zip,payload.zip" "/out:$out\CanoScan4200F-Setup.exe" setup.cs
Get-Item "$out\CanoScan4200F-*.exe" | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
