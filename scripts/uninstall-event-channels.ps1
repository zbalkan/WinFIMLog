#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
# Remove the consolidated log and obsolete split logs from earlier installations.
'WinFIMLog','WinFIM-Diagnostic','WinFIM-Baseline','WinFIM-Operational',
'WinFIMLog-Diagnostic','WinFIMLog-Baseline','WinFIMLog-Operational' | ForEach-Object {
    if ([Diagnostics.EventLog]::Exists($_)) {
        # Removal clears the log first. The installed descriptor lets Administrators only read it.
        & wevtutil.exe sl $_ '/ca:O:BAG:SYD:(A;;0xf0007;;;SY)(A;;0x7;;;BA)'
        if ($LASTEXITCODE) { throw "Could not get access to remove ${_}: $LASTEXITCODE" }
        Remove-EventLog -LogName $_
    }
}

if ((& wevtutil.exe ep) -contains 'WinFIMLog-Monitor') {
    & wevtutil.exe um (Join-Path $PSScriptRoot 'WinFIMLog.man')
    if ($LASTEXITCODE) { throw "Could not unregister the event provider: $LASTEXITCODE" }
}
# Unregistering keeps the channel's file, and the Event Log service closes it only after a moment.
$channelFile = Join-Path $env:SystemRoot 'System32\winevt\Logs\WinFIMLog%4Operational.evtx'
for ($attempt = 1; Test-Path -LiteralPath $channelFile; $attempt++) {
    try { Remove-Item -LiteralPath $channelFile -Force }
    catch {
        if ($attempt -ge 20) { throw }
        Start-Sleep -Milliseconds 500
    }
}
