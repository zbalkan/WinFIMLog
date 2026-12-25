#Requires -RunAsAdministrator
# Checks the times in the events of the installed service while the time zone and the clock change.
# It changes both on this computer and restores them, so run it only on a test computer.
param([int]$TimeoutSeconds = 90)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WinFIMLogEvents.ps1')
function Assert([bool]$Condition, [string]$Message) { if (-not $Condition) { throw "FAILED: $Message" }; Write-Host "ok: $Message" }

$run = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
$prefix = "winfimlog-time-$([Guid]::NewGuid().ToString('N'))"
$files = Join-Path $env:SystemRoot "System32\$prefix"
# The log is searched by position, because its times change with the clock.
$script:last = (Get-WinFIMLogEvent -MaxEvents 1).RecordId

function Wait-Finding([string]$Name) {
    $waited = [Diagnostics.Stopwatch]::StartNew()
    while ($waited.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        $query = "*[System[EventRecordID>$last and (EventID=7776 or EventID=7787)]]"
        foreach ($event in Get-WinEvent -LogName $WinFIMLogChannel -FilterXPath $query -ErrorAction SilentlyContinue) {
            $fields = Get-WinFIMLogFields $event
            if ($fields.ValueName -eq $Name -or $fields.TargetFilename -like "*\$Name.txt") { return $fields }
        }
        Start-Sleep -Milliseconds 500
    }
    throw "No finding arrived for '$Name'."
}

function Assert-FindingTime([string]$Step) {
    # Findings must show when the change happened, however long their handling takes.
    $tolerance = [TimeSpan]::FromMilliseconds(100)
    $wrong = foreach ($kind in 'registry', 'file') {
        $name = "$prefix-$kind-$($Step -replace '\W', '-')"
        $before = [DateTimeOffset]::UtcNow
        if ($kind -eq 'registry') { Set-ItemProperty $run $name 'x' } else { [IO.File]::WriteAllText((Join-Path $env:SystemRoot "System32\$name.txt"), 'x') }
        $after = [DateTimeOffset]::UtcNow
        $fields = Wait-Finding $name
        if ($fields.OccurredAtSource -ne $(if ($kind -eq 'registry') { 'KernelEvent' } else { 'Notification' })) { "$kind OccurredAtSource" }
        foreach ($field in 'OccurredAt', 'AttributionSourceTimestamp') {
            $time = [DateTimeOffset]::Parse($fields[$field], [cultureinfo]::InvariantCulture)
            $good = $time -ge $before - $tolerance -and $time -le $after + $tolerance -and $time.Offset -eq [TimeSpan]::Zero
            Write-Host "$Step, $kind, ${field}: $($fields[$field]), $([Math]::Round(($time - $before).TotalMilliseconds)) ms after the start of the change, $($fields.OccurredAtSource)"
            if (-not $good) { "$kind $field" }
        }
    }
    if ($wrong) { $script:failures += "${Step}: $($wrong -join ', ')" }
}

function Wait-Baseline([string]$Step) {
    # Baselines must continue at their interval, although the next one lies in the future of the new clock.
    # The shortest interval is one minute.
    $from = (Get-WinEvent -LogName $WinFIMLogChannel -MaxEvents 1).RecordId
    $waited = [Diagnostics.Stopwatch]::StartNew()
    while ($waited.Elapsed.TotalSeconds -lt 60 + $TimeoutSeconds) {
        $found = Get-WinEvent -LogName $WinFIMLogChannel -FilterXPath "*[System[EventRecordID>$from and EventID=7780]]" -ErrorAction SilentlyContinue |
            Where-Object { $_.Message -match 'Completed registry baseline' }
        if ($found) { Write-Host "$Step, next baseline after $([Math]::Round($waited.Elapsed.TotalSeconds)) s"; return }
        Start-Sleep -Seconds 1
    }
    $script:failures += "${Step}: no baseline within $(60 + $TimeoutSeconds) seconds"
}

function Assert-ClockEvent([string]$Step, [string]$Reason, [long]$From, [double]$Minutes) {
    $waited = [Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Seconds 1
        $found = @(Get-WinEvent -LogName $WinFIMLogChannel -FilterXPath "*[System[EventRecordID>$From and EventID=7799]]" -ErrorAction SilentlyContinue |
            ForEach-Object { Get-WinFIMLogFields $_ })
    } while (-not $found -and $waited.Elapsed.TotalSeconds -lt $TimeoutSeconds)
    # Another event for the same change would follow within a second.
    Start-Sleep -Seconds 3
    $found = @(Get-WinEvent -LogName $WinFIMLogChannel -FilterXPath "*[System[EventRecordID>$From and EventID=7799]]" -ErrorAction SilentlyContinue |
        ForEach-Object { Get-WinFIMLogFields $_ })
    foreach ($fields in $found) { Write-Host "$Step, clock event: $(($fields.Keys | Where-Object { $_ -notin 'RecordId', 'ScopeHash' } | Sort-Object | ForEach-Object { "$_=$($fields[$_])" }) -join '; ')" }
    $good = $found.Count -eq 1 -and $found[0].Reason -eq $Reason
    if ($good) {
        $difference = [DateTimeOffset]::Parse($found[0].CurrentTime, [cultureinfo]::InvariantCulture) - [DateTimeOffset]::Parse($found[0].PreviousTime, [cultureinfo]::InvariantCulture)
        $good = [Math]::Abs($difference.TotalMilliseconds - $found[0].DifferenceMs) -le 1
    }
    if ($good -and $Reason -eq 'TimeZoneChanged') { $good = $found[0].PreviousTimeZone -eq $zone -and [Math]::Abs($found[0].DifferenceMs) -lt 1000 -and $found[0].CurrentTimeZone -eq (tzutil.exe /g) -and $found[0].CurrentUtcOffsetMinutes -eq [DateTimeOffset]::Now.Offset.TotalMinutes }
    # The newest recorded event is up to some minutes old.
    elseif ($good) { $good = [Math]::Abs($found[0].DifferenceMs / 60000 - $Minutes) -lt $(if ($Reason -eq 'ClockSet') { 0.5 } else { 5 }) }
    if (-not $good) { $script:failures += "${Step}: $($found.Count) clock events, expected one with $Reason" }
}

function Get-Position { (Get-WinEvent -LogName $WinFIMLogChannel -MaxEvents 1).RecordId }

function Move-Clock([TimeSpan]$By) { [void](Set-Date -Date ([DateTime]::Now + $By)) }

$failures = @()
$preferences = 'HKLM:\SOFTWARE\WinFIMLog'
if ($null -ne (Get-ItemProperty 'HKLM:\SOFTWARE\Policies\WinFIMLog' -Name RegistrySnapshotInterval -ErrorAction SilentlyContinue)) { throw 'A policy sets RegistrySnapshotInterval and would override this test.' }
$interval = (Get-ItemProperty $preferences -Name RegistrySnapshotInterval -ErrorAction SilentlyContinue).RegistrySnapshotInterval
$zone = (tzutil.exe /g)
$clock = [Diagnostics.Stopwatch]::StartNew()
$began = [DateTime]::UtcNow
# Windows would otherwise correct the clock in the middle of a step.
$timeServices = @(Get-Service W32Time, vmictimesync -ErrorAction SilentlyContinue | Where-Object Status -eq 'Running')
try {
    $timeServices | Stop-Service -Force -ErrorAction SilentlyContinue
    Assert-FindingTime 'normal'
    $position = Get-Position
    tzutil.exe /s 'Tonga Standard Time'
    [TimeZoneInfo]::ClearCachedData()
    Assert-ClockEvent 'another time zone' 'TimeZoneChanged' $position
    Assert-FindingTime 'another time zone'
    # The service reads the time zone when it starts.
    if (-not (Test-Path $preferences)) { New-Item $preferences | Out-Null }
    Set-ItemProperty $preferences RegistrySnapshotInterval 60 -Type DWord
    Restart-Service WinFIMLog
    Start-Sleep -Seconds 15
    Assert-FindingTime 'restart in another time zone'
    $position = Get-Position
    Move-Clock ([TimeSpan]::FromMinutes(20))
    Assert-ClockEvent 'clock set forward' 'ClockSet' $position 20
    Assert-FindingTime 'clock set forward'
    $position = Get-Position
    Move-Clock ([TimeSpan]::FromMinutes(-50))
    Assert-ClockEvent 'clock set back' 'ClockSet' $position -50
    Wait-Baseline 'clock set back'
    Assert-FindingTime 'clock set back'
    # The newest event is from before the clock was set back, and thus 50 minutes further ahead.
    Stop-Service WinFIMLog
    $position = Get-Position
    Move-Clock ([TimeSpan]::FromMinutes(-60))
    Start-Service WinFIMLog
    Assert-ClockEvent 'clock set back during a stop' 'ClockBehindRecordedEvents' $position -110
    Restart-Service WinFIMLog
    Assert-ClockEvent 'another start' 'ClockBehindRecordedEvents' $position -110
    Assert-FindingTime 'clock set back during a stop'
}
finally {
    if ($null -ne $interval) { Set-ItemProperty $preferences RegistrySnapshotInterval $interval -Type DWord }
    else { Remove-ItemProperty $preferences RegistrySnapshotInterval -ErrorAction SilentlyContinue }
    tzutil.exe /s $zone
    [TimeZoneInfo]::ClearCachedData()
    [void](Set-Date -Date ($began + $clock.Elapsed).ToLocalTime())
    $timeServices | Start-Service -ErrorAction SilentlyContinue
    # The service reads the restored settings when it starts.
    Restart-Service WinFIMLog -ErrorAction SilentlyContinue
    Get-Item $run | ForEach-Object Property | Where-Object { $_ -like "$prefix*" } | ForEach-Object { Remove-ItemProperty $run $_ }
    Remove-Item "$files*" -Force -ErrorAction SilentlyContinue
}
$failures | ForEach-Object { Write-Host "WRONG TIME: $_" }
Assert (-not $failures) 'findings show in UTC when the change happened, and clock changes do not stop the service'
Write-Host 'Event time test passed.' -ForegroundColor Green
exit 0
