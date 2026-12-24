#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WinFIMLogEvents.ps1')
# Join the lines: -notmatch on an array returns the other lines, which is always true.
$configuration = (& wevtutil.exe gl $WinFIMLogChannel) -join "`n"
if ($LASTEXITCODE -or $configuration -notmatch 'enabled: true') { throw "$WinFIMLogChannel is unavailable" }
if ($configuration -notmatch 'isolation: Custom') { throw "$WinFIMLogChannel does not enforce its write permission" }
$access = ($configuration -split "`n" | Select-String 'channelAccess:').ToString()
$serviceSid = (sc.exe showsid WinFIMLog | Select-String 'S-1-5-80-[0-9-]+').Matches.Value
# 0x2 is write access and 0xf0007 is full access.
$writers = [regex]::Matches($access, '\(A;;(0x2|0xf0007);;;([^)]+)\)') | ForEach-Object { $_.Groups[2].Value } | Sort-Object
if (($writers -join ',') -ne (($serviceSid, 'SY' | Sort-Object) -join ',')) { throw "$WinFIMLogChannel has unexpected writers: $access" }

$heartbeat = Get-WinFIMLogEvent -Id 7790 -MaxEvents 1
if (-not $heartbeat) { throw 'No heartbeat was found.' }
foreach ($field in 'RecordId','ScopeHash','QueueDepth','OldestItemAgeMs','Accepted','Processed','Dropped','EnrichmentFailures','EventOutboxPending') {
    if (-not $heartbeat.Fields[$field]) { throw "Heartbeat field '$field' is absent." }
}
Write-Host 'Phase 5 event channel and service-SID ACL checks passed.'
