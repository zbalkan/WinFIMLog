#Requires -RunAsAdministrator
# Files that are created and deleted while WinFIMLog misses changes must still be reported. The
# system drive needs an NTFS change journal, for example: fsutil usn createjournal m=0x10000000 a=0x1000000 C:
param([string]$ServiceName = 'WinFIMLog', [int]$BurstCount = 2000, [int]$OtherCount = 100000)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WinFIMLogEvents.ps1')
$preferences = 'HKLM:\SOFTWARE\WinFIMLog'
$folder = Join-Path $env:SystemDrive "WinFIMLogJournal-$([Guid]::NewGuid())"
$monitored = Join-Path $folder 'monitored'
$other = Join-Path $folder 'other'
$old = Get-ItemProperty $preferences

function Assert($Condition, [string]$Message) { if (-not $Condition) { throw "Failed: $Message" }; Write-Host "ok: $Message" }

function Wait-Replay([datetime]$After) {
    # The message follows the events of the same replay by moments, because both wait in a queue.
    $deadline = (Get-Date).AddMinutes(3)
    do {
        Start-Sleep -Seconds 2
        $message = Get-WinFIMLogEvent -StartTime $After -Id 7780 | Where-Object { $_.Fields.Message -match 'entries of the NTFS change journal' } | Select-Object -First 1
        if ($message) { Start-Sleep -Seconds 5; Write-Host $message.Fields.Message; return $message.Fields.Message }
    } while ((Get-Date) -lt $deadline)
    Get-WinFIMLogEvent -StartTime $After -Id 7770, 7771, 7780, 7791 | Select-Object -Last 20 | ForEach-Object { Write-Host "$($_.Id) $($_.Fields.Message) $($_.Fields.Reason) $($_.Fields.Exception)" }
    throw 'The change journal was not read.'
}

function New-ShortLivedFiles([string]$Directory, [int]$Count) {
    foreach ($number in 1..$Count) { $path = "$Directory\$number.tmp"; [IO.File]::WriteAllText($path, 'x'); [IO.File]::Delete($path) }
}

try {
    New-Item $monitored, $other -ItemType Directory -Force | Out-Null
    Stop-Service $ServiceName
    Set-ItemProperty $preferences -Name MonitoredPaths -Value ([string[]]@($monitored))
    $first = Get-Date
    Start-Service $ServiceName
    Wait-Replay $first | Out-Null
    # The position is stored a little later.
    Start-Sleep -Seconds 15

    Stop-Service $ServiceName
    $before = [DateTimeOffset]::UtcNow
    New-Item "$monitored\gone" -ItemType Directory | Out-Null
    Set-Content "$monitored\gone\tool.exe" 'x'
    Remove-Item "$monitored\gone" -Recurse
    $after = [DateTimeOffset]::UtcNow
    New-ShortLivedFiles $other $OtherCount
    $start = Get-Date
    Start-Service $ServiceName
    Wait-Replay $start | Out-Null
    $process = Get-Process -Id (Get-CimInstance Win32_Service -Filter "Name='$ServiceName'").ProcessId
    Write-Host "Peak memory of the service: $([math]::Round($process.PeakWorkingSet64 / 1MB)) MB"
    $events = @(Get-WinFIMLogEvent -StartTime $start -Id 7776, 7778 | Where-Object { $_.Fields.OccurredAtSource -eq 'ChangeJournal' })
    foreach ($id in 7776, 7778) {
        $found = @($events | Where-Object { $_.Id -eq $id -and $_.Fields.TargetFilename -eq "$monitored\gone\tool.exe" })
        Assert ($found.Count -eq 1) "one event $id for a file that existed only while the service was stopped"
        $time = [DateTimeOffset]::Parse($found[0].Fields.OccurredAt, [cultureinfo]::InvariantCulture)
        Assert ($time -ge $before.AddSeconds(-1) -and $time -le $after.AddSeconds(1)) 'it has the time of the change'
    }
    Assert (-not ($events | Where-Object { -not $_.Fields.TargetFilename.StartsWith($monitored) })) 'nothing outside the monitored folder is reported'
    Assert (-not (Get-WinFIMLogEvent -StartTime $start -Id 7791 | Where-Object { $_.Fields.Source -eq 'ChangeJournal' })) 'the journal was complete'

    # A queue for one notification loses most of a burst.
    Set-ItemProperty $preferences -Name CaptureQueueCapacity -Value 1
    Restart-Service $ServiceName
    Start-Sleep -Seconds 25
    $burst = Get-Date
    New-ShortLivedFiles $monitored $BurstCount
    # Every lost notification is an event too, so the delivery takes a while. Wait as long as it goes on.
    $total = 0
    do {
        $previous = $total
        Start-Sleep -Seconds 30
        $total = @(Get-WinFIMLogEvent -StartTime $burst).Count
        $deleted = @(Get-WinFIMLogEvent -StartTime $burst -Id 7778)
        $names = @($deleted | ForEach-Object { $_.Fields.TargetFilename } | Sort-Object -Unique)
    } while ($names.Count -lt $BurstCount -and $total -gt $previous + 10 -and (Get-Date) -lt $burst.AddMinutes(15))
    $live = @($deleted | Where-Object { $_.Fields.OccurredAtSource -eq 'Notification' })
    $lost = Get-WinFIMLogEvent -StartTime $burst -Id 7791 | Where-Object { $_.Fields.Reason -eq 'CaptureQueueFull' -and $_.Fields.Scope -eq $monitored }
    Assert $lost 'the burst lost notifications'
    Write-Host "$([int]((Get-Date) - $burst).TotalSeconds) seconds, $total events. Deleted files: $BurstCount. Reported live: $($live.Count). Events 7778: $($deleted.Count)."
    Assert ($names.Count -eq $BurstCount) "all $BurstCount files of the burst are reported, found $($names.Count)"
    Write-Host 'Change journal test passed.' -ForegroundColor Green
}
finally {
    foreach ($name in 'MonitoredPaths', 'CaptureQueueCapacity') { Set-ItemProperty $preferences -Name $name -Value $old.$name }
    Restart-Service $ServiceName -ErrorAction SilentlyContinue
    Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue
}
