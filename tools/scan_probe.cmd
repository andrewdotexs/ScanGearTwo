@echo off
rem Starts the TWAIN probe with the ScanGear folder on PATH.
rem TPM.DLL imports SCANINTF/IOP/NBS4MB/... statically, and CISDS.DS loads it by full path,
rem so those dependencies are only found if the DS folder is on the DLL search path.
set "PATH=%SystemRoot%\twain_32\CNQ4200;%PATH%"
start "" "%~dp0twain_probe.exe" "%SystemRoot%\twain_32.dll" "%~dp0..\captures"
