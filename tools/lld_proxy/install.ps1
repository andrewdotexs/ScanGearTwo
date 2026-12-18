# Installs the lamp proxy: the vendor C:\Windows\System32\CNQL3203.DLL becomes CNQL3203_orig.dll
# (checked by hash), the proxy built by build.ps1 takes its name, tools\CNQL3203.ini replaces the
# installed ini (the previous one is kept as CNQL3203.ini.preproxy) and the calibration cache
# %TEMP%\CNQL3203.cal is set aside so that the next scan calibrates again. restore.ps1 undoes it.
# Run elevated; close ScanGear first. The STI service is restarted even if a step fails.
$ErrorActionPreference = 'Stop'
$vendorHash = '4A432373B13C87488E3B4791EE29515FDA735334B5A8C98E6A031763E20FC49B'
$sys = [Environment]::SystemDirectory
$dll = Join-Path $sys 'CNQL3203.DLL'
$orig = Join-Path $sys 'CNQL3203_orig.dll'
$ini = Join-Path $sys 'CNQL3203.ini'
$proxy = Join-Path $PSScriptRoot 'CNQL3203.DLL'
$out = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\captures\lld_proxy_install.txt'))
Start-Transcript $out -Append | Out-Null

Stop-Service stisvc -Force
try {
    if (Test-Path $orig) {
        if ((Get-FileHash $orig).Hash -ne $vendorHash) { throw "$orig is not the vendor DLL" }
    } else {
        if ((Get-FileHash $dll).Hash -ne $vendorHash) { throw "$dll is not the vendor DLL" }
        Copy-Item $dll $orig
    }
    Copy-Item $proxy $dll -Force
    if (-not (Test-Path "$ini.preproxy")) { Copy-Item $ini "$ini.preproxy" }
    Copy-Item (Join-Path $PSScriptRoot '..\CNQL3203.ini') $ini -Force
    $cal = Join-Path $env:TEMP 'CNQL3203.cal'
    if (Test-Path $cal) { Move-Item $cal "$cal.preproxy-$(Get-Date -Format yyyyMMdd-HHmmss)" }
    Get-Item $dll, $orig, $ini | Select-Object Name, Length, LastWriteTime | Format-Table | Out-String
    "installed"
}
finally {
    Start-Service stisvc
    Stop-Transcript | Out-Null
}
