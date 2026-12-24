#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
# Remove the classic logs of versions before 0.2.0, which did not have an event provider.
'WinFIMLog','WinFIM-Diagnostic','WinFIM-Baseline','WinFIM-Operational',
'WinFIMLog-Diagnostic','WinFIMLog-Baseline','WinFIMLog-Operational' | ForEach-Object {
    if ([Diagnostics.EventLog]::Exists($_)) {
        # Removal clears the log first. The installed descriptor lets Administrators only read it.
        & wevtutil.exe sl $_ '/ca:O:BAG:SYD:(A;;0xf0007;;;SY)(A;;0x7;;;BA)'
        if ($LASTEXITCODE) { throw "Could not get access to remove ${_}: $LASTEXITCODE" }
        Remove-EventLog -LogName $_
    }
}

# .NET registers this source in the Application log when the service starts.
if ([Diagnostics.EventLog]::SourceExists('WinFIMLog')) { Remove-EventLog -Source 'WinFIMLog' }

if ((& wevtutil.exe ep) -contains 'DeltaZulu-WinFIMLog-Monitor') {
    & wevtutil.exe um (Join-Path $PSScriptRoot 'WinFIMLog.man')
    if ($LASTEXITCODE) { throw "Could not unregister the event provider: $LASTEXITCODE" }
}
# Unregistering keeps the channel's file. The Event Log service may hold it open, which must not
# stop the uninstall.
$file = Join-Path $env:SystemRoot 'System32\winevt\Logs\DeltaZulu-WinFIMLog-Monitor%4Operational.evtx'
for ($attempt = 1; $attempt -le 20 -and (Test-Path -LiteralPath $file); $attempt++) {
    try { Remove-Item -LiteralPath $file -Force }
    catch { Start-Sleep -Milliseconds 500 }
}
if (Test-Path -LiteralPath $file) { Write-Warning "Windows still uses $file. Delete it after a restart." }
