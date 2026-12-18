# Builds CNQL3203.DLL (the lamp proxy) into this folder: rc.exe for the version resource, rustc for
# proxy.rs as a static library, lib.exe for the export table (forwarders + DoCalibration) from
# proxy.def, then the MSVC linker. link.exe 14.51 reports every forwarder given by /DEF or /EXPORT as
# an unresolved symbol as soon as any object file is linked, but accepts them prebuilt in an .exp
# (rustc's own cdylib link fails the same way).
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$kits = 'C:\Program Files (x86)\Windows Kits\10'
$rc = Get-ChildItem "$kits\bin\*\x64\rc.exe" | Sort-Object FullName | Select-Object -Last 1
$sdk = $rc.Directory.Parent.Name
$link = Get-ChildItem 'C:\Program Files\Microsoft Visual Studio\*\*\VC\Tools\MSVC\*\bin\HostX64\x64\link.exe' |
    Sort-Object FullName | Select-Object -Last 1
$lib = Join-Path $link.Directory.FullName 'lib.exe'
$msvcLib = Join-Path $link.Directory.FullName '..\..\..\lib\x64'

& $rc.FullName /nologo /i "$kits\Include\$sdk\um" /i "$kits\Include\$sdk\shared" /fo proxy.res proxy.rc
if ($LASTEXITCODE) { throw "rc failed" }
rustc --edition 2021 --crate-type staticlib --crate-name cnql3203 -O -C panic=abort -C target-feature=+crt-static `
    -o proxy.lib proxy.rs
if ($LASTEXITCODE) { throw "rustc failed" }
& $lib /nologo /DEF:proxy.def /MACHINE:X64 /OUT:exports.lib
if ($LASTEXITCODE) { throw "lib failed" }
& $link.FullName /nologo /DLL /MACHINE:X64 /OUT:CNQL3203.DLL /OPT:REF,ICF `
    "/LIBPATH:$msvcLib" "/LIBPATH:$kits\Lib\$sdk\um\x64" "/LIBPATH:$kits\Lib\$sdk\ucrt\x64" `
    exports.exp proxy.lib proxy.res kernel32.lib ntdll.lib userenv.lib ws2_32.lib dbghelp.lib /DEFAULTLIB:libcmt
if ($LASTEXITCODE) { throw "link failed" }
Get-Item CNQL3203.DLL | Select-Object Name, Length
