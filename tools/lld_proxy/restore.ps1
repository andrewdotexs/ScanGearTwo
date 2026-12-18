# Undoes install.ps1: puts the vendor CNQL3203.DLL back (checked by hash) and the ini that was
# installed before the proxy. Run elevated; close ScanGear first.
$ErrorActionPreference = 'Stop'
$vendorHash = '4A432373B13C87488E3B4791EE29515FDA735334B5A8C98E6A031763E20FC49B'
$sys = [Environment]::SystemDirectory
$dll = Join-Path $sys 'CNQL3203.DLL'
$orig = Join-Path $sys 'CNQL3203_orig.dll'
$ini = Join-Path $sys 'CNQL3203.ini'
$out = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\captures\lld_proxy_install.txt'))
Start-Transcript $out -Append | Out-Null

Stop-Service stisvc -Force
try {
    if ((Get-FileHash $orig).Hash -ne $vendorHash) { throw "$orig is not the vendor DLL" }
    Copy-Item $orig $dll -Force
    Remove-Item $orig
    if (Test-Path "$ini.preproxy") { Move-Item "$ini.preproxy" $ini -Force }
    "restored"
}
finally {
    Start-Service stisvc
    Stop-Transcript | Out-Null
}
