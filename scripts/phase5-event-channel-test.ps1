#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ConvertFrom-WinFIMLogMessage.ps1')
$expected = 'WinFIMLog'
foreach ($name in $expected) {
    # Join the lines: -notmatch on an array returns the other lines, which is always true.
    $configuration = (& wevtutil.exe gl $name) -join "`n"
    if ($LASTEXITCODE -or $configuration -notmatch 'enabled: true') { throw "$name is unavailable" }
    if ($configuration -notmatch 'channelAccess:.*S-1-5-80-') { throw "$name does not grant the service SID access" }
    $access = ($configuration -split "`n" | Select-String 'channelAccess:').ToString()
    if ($access -match '\(A;;0x2;;;WD\)' -or $access -match '\(A;;0x2;;;BU\)') {
        throw "$name grants write access to an unauthorised broad identity"
    }
}

$heartbeat = Get-WinEvent -FilterHashtable @{ LogName='WinFIMLog'; ProviderName='WinFIMLog'; Id=7790 } -MaxEvents 1
$record = $heartbeat.Message | ConvertFrom-WinFIMLogMessage
if ($record.schemaVersion -ne 1 -or $record.recordType -ne 'Health') { throw 'Heartbeat is not a version-1 structured Health record.' }
foreach ($field in 'queueDepth','oldestItemAgeMs','accepted','processed','dropped','enrichmentFailures') {
    if ($null -eq $record.fields.$field) { throw "Heartbeat field '$field' is absent." }
}
Write-Host 'Phase 5 WinFIMLog Event Log and service-SID ACL checks passed.'
