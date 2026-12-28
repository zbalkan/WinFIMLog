#Requires -RunAsAdministrator
param(
    [string]$ServiceName = 'WinFIMLog',
    [int]$TimeoutMinutes = 60
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WinFIMLogEvents.ps1')
$preferences = 'HKLM:\SOFTWARE\WinFIMLog'
$policy = 'HKLM:\SOFTWARE\Policies\WinFIMLog'
$scopeConfiguration = if ((Get-ItemProperty $policy -Name MonitoredPaths -ErrorAction SilentlyContinue).MonitoredPaths) { $policy } else { $preferences }
$root = (Get-ItemProperty $scopeConfiguration -Name MonitoredPaths).MonitoredPaths |
    ForEach-Object { [Environment]::ExpandEnvironmentVariables($_) } |
    Where-Object { $_ -notmatch '\*' -and (Test-Path $_ -PathType Container) } |
    Select-Object -First 1
if (-not $root) { throw 'No concrete monitored root is available for the Phase 4 check.' }

function Wait-WinFIMLogEvent([datetime]$after, [int]$id, [scriptblock]$predicate, [string]$description) {
    $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
    do {
        $event = Get-WinFIMLogEvent -StartTime $after -Id $id | Where-Object $predicate | Select-Object -First 1
        if ($event) { return $event }
        Start-Sleep -Seconds 5
    } while ((Get-Date) -lt $deadline)
    Write-Host 'Service messages since the start of this step:'
    Get-WinFIMLogEvent -StartTime $after -Id 7770,7771,7780,7791 | Sort-Object TimeCreated | Select-Object -Last 40 |
        ForEach-Object { Write-Host "$($_.TimeCreated.ToString('HH:mm:ss')) $($_.Id) $($_.Message)" }
    throw "Timed out waiting for $description."
}

# Establish a complete comparison baseline while a monitored file keeps changing, as on a real host.
# The second scan of a snapshot takes the items of a folder in reverse order. The first name comes last there,
# so the file always changes between the two scans.
$busyFile = Join-Path $root "!winfimlog-busy-$([Guid]::NewGuid()).txt"
$writer = Start-Job { param($path) while ($true) { Set-Content -LiteralPath $path -Value ([Guid]::NewGuid()); Start-Sleep -Milliseconds 100 } } -ArgumentList $busyFile
try {
    for ($wait = 0; -not (Test-Path -LiteralPath $busyFile); $wait++) {
        if ($wait -ge 60 -or $writer.State -in 'Failed', 'Completed') { throw "The changing file was not created: $($writer | Receive-Job 2>&1)" }
        Start-Sleep -Seconds 1
    }
    $start = Get-Date
    Restart-Service $ServiceName
    Wait-WinFIMLogEvent $start 7780 { $_.Fields.Message -match 'Completed filesystem baseline' } 'the initial complete filesystem baseline' | Out-Null
    $table = Wait-WinFIMLogEvent $start 7780 { $_.Fields.Message -match 'monitored paths from the NTFS file table' } 'the list from the NTFS file table'
    Write-Host $table.Fields.Message
    $process = Get-Process -Id (Get-CimInstance Win32_Service -Filter "Name='$ServiceName'").ProcessId
    Write-Host "Peak memory of the service: $([math]::Round($process.PeakWorkingSet64 / 1MB)) MB"
    $changing = Wait-WinFIMLogEvent $start 7780 { $_.Fields.Message -match 'kept changing' } 'the list of items that kept changing'
    # The message shows the first 20 paths only.
    $count = if ($changing.Fields.Message -match 'stores (\d+) items') { [int]$Matches[1] } else { 0 }
    if ($count -le 20 -and -not $changing.Fields.Message.Contains($busyFile)) { throw "The changing file is not listed: $($changing.Fields.Message)" }
    Write-Host $changing.Fields.Message
}
finally {
    $writer | Stop-Job -PassThru | Remove-Job -Force
    Remove-Item -LiteralPath $busyFile -Force -ErrorAction SilentlyContinue
}

# A persistent change made while stopped must be found by the startup snapshot.
Stop-Service $ServiceName
$offlineFile = Join-Path $root "winfimlog-offline-$([Guid]::NewGuid()).txt"
Set-Content -LiteralPath $offlineFile -Value 'created while WinFIMLog was stopped'
$restart = Get-Date
Start-Service $ServiceName
$finding = Wait-WinFIMLogEvent $restart 7795 { $_.Fields.CurrentPath -eq $offlineFile } `
    'event 7795 for the offline persistent change'
$finding | Select-Object TimeCreated, Id, Message | Format-List

# Database deletion must build a complete baseline.
Stop-Service $ServiceName
$database = Join-Path $env:ProgramData 'FIM\fim.db'
Remove-Item -LiteralPath $database -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath "$database-log" -Force -ErrorAction SilentlyContinue
$databaseRestart = Get-Date
Start-Service $ServiceName
Wait-WinFIMLogEvent $databaseRestart 7780 { $_.Fields.Message -match 'Completed filesystem baseline' } 'a complete baseline after database deletion' | Out-Null

Remove-Item -LiteralPath $offlineFile -Force -ErrorAction SilentlyContinue
Write-Host 'Phase 4 snapshot smoke test passed.' -ForegroundColor Green
