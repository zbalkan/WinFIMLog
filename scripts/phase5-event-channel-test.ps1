#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WinFIMLogEvents.ps1')
# Join the lines: -notmatch on an array returns the other lines, which is always true.
$configuration = (& wevtutil.exe gl $WinFIMLogChannel) -join "`n"
if ($LASTEXITCODE -or $configuration -notmatch 'enabled: true') { throw "$WinFIMLogChannel is unavailable" }
if ($configuration -notmatch 'isolation: Custom') { throw "$WinFIMLogChannel does not enforce its write permission" }
$access = ($configuration -split "`n" | Select-String 'channelAccess:').ToString()
$serviceSid = (sc.exe showsid WinFIMLog | Select-String 'S-1-5-80-[0-9-]+').Matches.Value
# An access mask may combine rights, so every entry is checked for the write right, 0x2.
$writers = [regex]::Matches($access, '\(([^)]*)\)') | ForEach-Object {
    $type, $null, $mask, $null, $null, $account = $_.Groups[1].Value -split ';'
    if ($type -eq 'D') { return }
    if ($type -ne 'A' -or $mask -notmatch '^0x[0-9a-f]+$') { throw "$WinFIMLogChannel has an access entry that cannot be checked: $($_.Value)" }
    if ([Convert]::ToInt64($mask, 16) -band 2) { $account }
} | Sort-Object
if (($writers -join ',') -ne (($serviceSid, 'SY' | Sort-Object) -join ',')) { throw "$WinFIMLogChannel has unexpected writers: $access" }

$heartbeat = Get-WinFIMLogEvent -Id 7790 -MaxEvents 1
if (-not $heartbeat) { throw 'No heartbeat was found.' }
if ($heartbeat.Version -ne 1) { throw "The heartbeat has event version $($heartbeat.Version) instead of 1." }
foreach ($field in 'RecordId','ScopeHash','QueueDepth','OldestItemAgeMs','Accepted','Processed','Dropped','EnrichmentFailures','EventOutboxPending') {
    if (-not $heartbeat.Fields[$field]) { throw "Heartbeat field '$field' is absent." }
}
Write-Host 'Phase 5 event channel and service-SID ACL checks passed.'
