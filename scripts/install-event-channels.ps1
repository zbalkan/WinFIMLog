#Requires -RunAsAdministrator
[CmdletBinding()]
param([int64]$MaxBytes = 134217728)
$ErrorActionPreference = 'Stop'

# The channel grants write access to the service SID, which the service has only after this call.
& sc.exe sidtype WinFIMLog unrestricted | Out-Null
if ($LASTEXITCODE) { throw "Could not enable the WinFIMLog service SID. Install the service first: $LASTEXITCODE" }

# Register the provider that writes events with named fields. An upgrade replaces the old definition.
$manifest = Join-Path $PSScriptRoot 'WinFIMLog.man'
$resources = Join-Path $PSScriptRoot 'WinFIMLog.EventProvider.dll'
if ((& wevtutil.exe ep) -contains 'DeltaZulu-WinFIMLog-Monitor') {
    & wevtutil.exe um $manifest
    if ($LASTEXITCODE) { throw "Could not unregister the previous event provider: $LASTEXITCODE" }
}
& wevtutil.exe im $manifest "/rf:$resources" "/mf:$resources"
if ($LASTEXITCODE) { throw "Could not register the event provider: $LASTEXITCODE" }
& wevtutil.exe sl 'DeltaZulu-WinFIMLog-Monitor/Operational' "/ms:$MaxBytes"
if ($LASTEXITCODE) { throw "wevtutil failed for DeltaZulu-WinFIMLog-Monitor/Operational: $LASTEXITCODE" }
