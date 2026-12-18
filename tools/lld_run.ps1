# Runs lld_probe twice, as ScanGear would (lamp off for the dark read) and with the lamp left on,
# with the STI service stopped so that only this process talks to the scanner.
# Run elevated (stopping stisvc needs admin). The service is restarted even if a run fails.
# -Single runs only the first (ScanGear-like) pass, e.g. while filming the lamp.
# -WhiteOffset N (implies -Single) does the shading reads N half steps from home, over a white sheet.
# -DarkLampOn makes the single pass the --dark-lamp-on one: the dark read (lamp physically off) then
# uses the white read's mode, e.g. to measure an external light shone on the sheet.
# -LampStayOn (implies -Single) never lets the driver switch the lamp off during the calibration.
param([int]$Res = 67, [switch]$Single, [int]$WhiteOffset = 0, [switch]$DarkLampOn, [switch]$LampStayOn)
if ($WhiteOffset -gt 0 -or $DarkLampOn -or $LampStayOn) { $Single = $true }

$probe = Join-Path $PSScriptRoot 'lld_probe.exe'
$out = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\captures\lld_run.txt'))
"=== $(Get-Date -Format s) res=$Res" | Out-File $out -Append -Encoding utf8

Stop-Service stisvc -Force
try {
    foreach ($darkLampOn in $(if ($Single) { @([bool]$DarkLampOn) } else { @($false, $true) })) {
        $probeArgs = @('--res', $Res) + $(if ($darkLampOn) { @('--dark-lamp-on') } else { @() }) +
            $(if ($WhiteOffset -gt 0) { @('--white-offset', $WhiteOffset) } else { @() }) +
            $(if ($LampStayOn) { @('--lamp-stay-on') } else { @() })
        "--- lld_probe $probeArgs" | Out-File $out -Append -Encoding utf8
        & $probe @probeArgs 2>&1 | Out-File $out -Append -Encoding utf8
        "exit=$LASTEXITCODE" | Out-File $out -Append -Encoding utf8
    }
}
finally {
    Start-Service stisvc
}
