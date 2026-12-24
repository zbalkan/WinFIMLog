#Requires -RunAsAdministrator
# Checks the installed event provider on a real host: registration, named fields, readable
# text, and that nothing is lost while the channel is disabled.
param([int]$TimeoutSeconds = 90)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WinFIMLogEvents.ps1')
$provider = $WinFIMLogProvider
$channel = $WinFIMLogChannel
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

function Find-RegistryEvent([string]$ValueName) {
    # The filter runs inside Windows and works only because the field has a name.
    Get-WinEvent -LogName $channel -FilterXPath "*[EventData[Data[@Name='ValueName']='$ValueName']]" -ErrorAction SilentlyContinue |
        Where-Object Id -eq 7787 | Select-Object -First 1
}
function Wait-RegistryEvent([string]$ValueName, [scriptblock]$Between = {}) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $found = Find-RegistryEvent $ValueName
        if ($found) { return $found }
        & $Between
        Start-Sleep -Seconds 1
    }
    throw "No 7787 event arrived for value '$ValueName'."
}
function Assert([bool]$Condition, [string]$Message) { if (-not $Condition) { throw "FAILED: $Message" }; Write-Host "ok: $Message" }

$names = 'Plain', 'Hostile', 'Disabled' | ForEach-Object { "WinFIMLog$_-$([Guid]::NewGuid().ToString('N'))" }
try {
    $metadata = (& wevtutil.exe gp $provider /ge:true /gm:true) -join "`n"
    Assert ($LASTEXITCODE -eq 0 -and $metadata -match '7787') 'provider and its events are registered'
    $configuration = (& wevtutil.exe gl $channel) -join "`n"
    $serviceSid = (sc.exe showsid WinFIMLog | Select-String 'S-1-5-80-[0-9-]+').Matches.Value
    Assert ($configuration -match 'enabled: true') 'channel is enabled'
    Assert ($configuration.Contains("(A;;0x2;;;$serviceSid)")) 'channel grants write access to the service SID'

    if (-not (Test-Path $run)) { New-Item $run | Out-Null }

    # Repeat the change until monitoring has started.
    $attempt = 0
    $plain = Wait-RegistryEvent $names[0] { Set-ItemProperty $run $names[0] "`"C:\up.exe`" --silent $((++$script:attempt))" }
    $fields = Get-WinFIMLogFields $plain
    Write-Host ($plain.ToXml())
    Write-Host "MESSAGE: $($plain.Message)"
    Assert ($fields.Count -eq 22) 'event has all 22 named fields'
    Assert ($fields.TargetObject -match '^HKU\\.+\\Run\\' -and $fields.TargetObject.EndsWith("\$($names[0])") -and $fields.Details.StartsWith('"C:\up.exe" --silent')) 'key and data are stored as written'
    Assert ($fields.EvidenceMissingReason -eq '' -and $fields.RecordId -ne '') 'a missing value is empty'
    Assert ($fields.Image -eq (Get-Process -Id $PID).Path) 'Image is the full path of this process'
    Assert ($fields.ProcessName -eq (Get-Process -Id $PID).Name) 'ProcessName is kept separately'
    Assert ($plain.Message -match '^Registry modified: .+ \(user: .*, process: .*, PID: \d+\)$') 'readable text is rendered from the fields'

    Set-ItemProperty $run $names[1] ("x`nUsername: SYSTEM" + ('A' * 40000))
    $hostile = Get-WinFIMLogFields (Wait-RegistryEvent $names[1])
    Assert ($hostile.Details.StartsWith('x\u000AUsername: SYSTEM') -and $hostile.Details.EndsWith(']')) 'line break is escaped and oversized data is marked as truncated'
    Assert ($hostile.ProcessId -match '^\d+$') 'fields after hostile data keep their position'

    # The service truncates each value to 4096 characters. No template has more than six fields that
    # can reach it. Windows drops an event that is too large without telling the writer.
    $largest = "WinFIMLogLargest-$([Guid]::NewGuid().ToString('N'))"
    $writer = Join-Path $env:RUNNER_TEMP 'write-largest-event.ps1'
    Set-Content $writer @"
`$long = 'x' * 4096
`$values = @('time', '$largest', ('s' * 71), 'RenamedOrMoved', `$long, `$long, 'File', ('h' * 64), ('h' * 64), '1', '1', `$long, `$long) +
    @('m' * 32) * 8 + @('1', ('p' * 255), `$long, ('S' * 184), `$long)
New-WinEvent -ProviderName $provider -Id 7777 -Version 1 -Payload `$values
"@
    # The channel accepts writes only from the service and SYSTEM, so the task runs as SYSTEM.
    $action = New-ScheduledTaskAction -Execute (Get-Process -Id $PID).Path -Argument "-NoProfile -File `"$writer`""
    Register-ScheduledTask $largest -Action $action -User SYSTEM -RunLevel Highest | Out-Null
    try {
        Start-ScheduledTask $largest
        $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
        do {
            Start-Sleep -Seconds 1
            $record = Get-WinEvent -LogName $channel -FilterXPath "*[EventData[Data[@Name='RecordId']='$largest']]" -ErrorAction SilentlyContinue
        } until ($record -or (Get-Date) -ge $deadline)
        Write-Host "Writer result: $((Get-ScheduledTaskInfo $largest).LastTaskResult)"
    }
    finally { Unregister-ScheduledTask $largest -Confirm:$false }
    Assert ([bool]$record) 'the largest possible event is stored'
    $stored = Get-WinFIMLogFields $record
    Assert ($stored.Count -eq 26 -and $stored.TargetFilename.Length -eq 4096 -and $stored.User.Length -eq 4096) 'the largest event is complete'

    $denied = try { New-WinEvent -ProviderName $provider -Id 7780 -Version 1 -Payload 'time', "$largest-forged", 'c', 'm', 'e'; $null } catch { $_ }
    Start-Sleep -Seconds 3
    $forged = Get-WinEvent -LogName $channel -FilterXPath "*[EventData[Data[@Name='RecordId']='$largest-forged']]" -ErrorAction SilentlyContinue
    Assert (-not $forged) "an administrator cannot write events as WinFIMLog ($denied)"

    $before = Get-Date
    & wevtutil.exe sl $channel /e:false
    if ($LASTEXITCODE) { throw "Could not disable the channel: $LASTEXITCODE" }
    Set-ItemProperty $run $names[2] 'written while disabled'
    Start-Sleep -Seconds 20
    Assert (-not (Find-RegistryEvent $names[2])) 'nothing is recorded while the channel is disabled'
    $fallback = Get-WinEvent -FilterHashtable @{ LogName='Application'; ProviderName='.NET Runtime'; StartTime=$before } -ErrorAction SilentlyContinue |
        Where-Object Message -like '*WinFIMLog could not write*'
    Assert ([bool]$fallback) 'the Application log names the unavailable channel'
    & wevtutil.exe sl $channel /e:true
    if ($LASTEXITCODE) { throw "Could not enable the channel: $LASTEXITCODE" }
    Assert ([bool](Wait-RegistryEvent $names[2])) 'the outbox kept the event and delivered it later'
    Assert ([bool](Get-WinFIMLogEvent -Id 7780 -MaxEvents 1)) 'service messages use the same channel'
    Assert (-not [Diagnostics.EventLog]::Exists('WinFIMLog')) 'the classic log is not created'
    Write-Host 'Event provider test passed.' -ForegroundColor Green
}
finally {
    & wevtutil.exe sl $channel /e:true
    foreach ($name in $names) { Remove-ItemProperty $run $name -ErrorAction SilentlyContinue }
}
