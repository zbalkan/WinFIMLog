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
function Wait-FileEvent([string]$Path, [int]$Id, [datetime]$After = [datetime]::Now.AddMinutes(-1)) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $found = Get-WinFIMLogEvent -StartTime $After -Id $Id | Where-Object { $_.Fields.TargetFilename -eq $Path } | Select-Object -First 1
        if ($found) { return $found }
        Start-Sleep -Seconds 1
    } while ((Get-Date) -lt $deadline)
    throw "No $Id event arrived for '$Path'."
}
function Assert([bool]$Condition, [string]$Message) { if (-not $Condition) { throw "FAILED: $Message" }; Write-Host "ok: $Message" }

$names = 'Plain', 'Hostile', 'Disabled' | ForEach-Object { "WinFIMLog$_-$([Guid]::NewGuid().ToString('N'))" }
$createdRun = $false
$marker = $byThis = $byChild = $shared = $series = $ended = $task = $createdKey = $created = $linkPath = $newClass = $null
try {
    $metadata = (& wevtutil.exe gp $provider /ge:true /gm:true) -join "`n"
    Assert ($LASTEXITCODE -eq 0 -and $metadata -match '7787') 'provider and its events are registered'
    $configuration = (& wevtutil.exe gl $channel) -join "`n"
    $serviceSid = (sc.exe showsid WinFIMLog | Select-String 'S-1-5-80-[0-9-]+').Matches.Value
    Assert ($configuration -match 'enabled: true') 'channel is enabled'
    Assert ($configuration -match 'maxSize: 1073741824\b') 'the log holds 1 GB'
    Assert ($configuration.Contains("(A;;0x2;;;$serviceSid)")) 'channel grants write access to the service SID'

    $createdRun = -not (Test-Path $run)
    if ($createdRun) { New-Item $run | Out-Null }

    # Repeat the change until monitoring has started.
    $attempt = 0
    $plain = Wait-RegistryEvent $names[0] { Set-ItemProperty $run $names[0] "`"C:\up.exe`" --silent $((++$script:attempt))" }
    $fields = Get-WinFIMLogFields $plain
    Write-Host ($plain.ToXml())
    Write-Host "MESSAGE: $($plain.Message)"
    Assert ($fields.Count -eq 23) 'event has all 23 named fields'
    Assert ($fields.OccurredAtSource -eq 'KernelEvent') 'the time comes from the kernel'
    Assert ($fields.TargetObject -match '^HKU\\.+\\Run\\' -and $fields.TargetObject.EndsWith("\$($names[0])") -and $fields.Details.StartsWith('"C:\up.exe" --silent')) 'key and data are stored as written'
    Assert ($fields.EvidenceMissingReason -eq '' -and $fields.RecordId -ne '') 'a missing value is empty'
    Assert ($fields.Image -eq (Get-Process -Id $PID).Path) 'Image is the full path of this process'
    Assert ($fields.ProcessName -eq (Get-Process -Id $PID).Name) 'ProcessName is kept separately'
    Assert ($plain.Message -match '^Registry modified: .+ \(user: .*, process: .*, PID: \d+\)$') 'readable text is rendered from the fields'

    Set-ItemProperty $run $names[1] ("x`nUsername: SYSTEM" + ('A' * 40000))
    $hostile = Get-WinFIMLogFields (Wait-RegistryEvent $names[1])
    Assert ($hostile.Details.StartsWith('x\u000AUsername: SYSTEM') -and $hostile.Details.EndsWith(']')) 'line break is escaped and oversized data is marked as truncated'
    Assert ($hostile.ProcessId -match '^\d+$') 'fields after hostile data keep their position'

    # Programs use the same call to create a key and to open an existing one. Only a creation is a
    # finding. For a nested key, Windows first refuses the whole path and then creates each part.
    $createdKey = "winfimlog-key-$([Guid]::NewGuid().ToString('N'))"
    $regPath = "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run\$createdKey"
    $createdAt = Get-Date
    & reg.exe add $regPath /f | Out-Null
    foreach ($repeat in 1..5) { & reg.exe add $regPath /f | Out-Null }
    & reg.exe add "$regPath\outer\inner" /f | Out-Null
    & reg.exe add $regPath /v $createdKey /d last /f | Out-Null
    [void](Wait-RegistryEvent $createdKey)
    # Events of one batch arrive in any order, so wait for all keys and then for possible extra events.
    $expected = $regPath, "$regPath\outer", "$regPath\outer\inner"
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        Start-Sleep -Seconds 5
        $complete = -not ($expected | Where-Object { $_ -notin $created })
        $created = @(Get-WinFIMLogEvent -StartTime $createdAt -Id 7786 | ForEach-Object { $_.Fields.TargetObject } | Where-Object { $_ -like "*$createdKey*" } | Sort-Object)
    } while (-not $complete -and (Get-Date) -lt $deadline)
    Write-Host "Created keys: $($created -join '; ')"
    Assert (($created -join '|') -eq ($expected -join '|')) 'each new key is reported once and an existing key is not reported as created'

    # Calls that change nothing must not become findings: opening a key through a registry link such as
    # CurrentControlSet, a refused deletion, deleting a missing value, and tagging an open handle.
    Add-Type -Namespace WinFIMLogTest -Name RegistryCalls -MemberDefinition @'
[DllImport("advapi32", CharSet = CharSet.Unicode)] public static extern int RegDeleteKeyW(Microsoft.Win32.SafeHandles.SafeRegistryHandle key, string name);
[DllImport("advapi32", CharSet = CharSet.Unicode)] public static extern int RegDeleteValueW(Microsoft.Win32.SafeHandles.SafeRegistryHandle key, string name);
[DllImport("ntdll")] public static extern int NtSetInformationKey(Microsoft.Win32.SafeHandles.SafeRegistryHandle key, int kind, ref int data, int length);
'@
    $unchangedAt = Get-Date
    $schannel = 'HKLM\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL'
    $linkPath = "$schannel\$createdKey"
    foreach ($repeat in 1..3) { & reg.exe add $schannel /f | Out-Null }
    & reg.exe add $linkPath /f | Out-Null
    $open = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($regPath.Substring(5), $true)
    try {
        $tag = 0
        Assert ([WinFIMLogTest.RegistryCalls]::NtSetInformationKey($open.Handle, 5, [ref]$tag, 4) -eq 0) 'an open handle can be tagged'
        Assert ([WinFIMLogTest.RegistryCalls]::RegDeleteKeyW($open.Handle, 'outer') -ne 0) 'Windows refuses to delete a key that has subkeys'
        Assert ([WinFIMLogTest.RegistryCalls]::RegDeleteValueW($open.Handle, 'missing') -ne 0) 'a missing value cannot be deleted'
        Assert ([WinFIMLogTest.RegistryCalls]::RegDeleteValueW($open.Handle, $createdKey) -eq 0) 'an existing value can be deleted'
    }
    finally { $open.Dispose() }
    $expected = "7786 $linkPath", "7788 $regPath\$createdKey"
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $found = @()
    do {
        Start-Sleep -Seconds 5
        $complete = -not ($expected | Where-Object { $_ -notin $found })
        $found = @(Get-WinFIMLogEvent -StartTime $unchangedAt -Id 7786, 7787, 7788 |
            # reg.exe really writes an empty default value whenever it adds a key without a value.
            Where-Object { -not ($_.Id -eq 7787 -and $_.Fields.ProcessName -eq 'reg' -and -not $_.Fields.ValueName) } |
            Where-Object { $_.Fields.TargetObject -like "*$createdKey*" -or ($_.Fields.TargetObject -eq $schannel -and $_.Fields.ProcessName -eq 'reg') } |
            ForEach-Object { "$($_.Id) $($_.Fields.TargetObject)" } | Sort-Object)
    } while (-not $complete -and (Get-Date) -lt $deadline)
    Write-Host "Registry findings: $($found -join '; ')"
    Assert (($found -join '|') -eq ($expected -join '|')) 'only calls that changed the registry are reported'

    # A value can change again before its event is handled. Each finding must show what its own call
    # wrote, and a refused call wrote nothing.
    $writtenAt = Get-Date
    $open = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($regPath.Substring(5), $true)
    try {
        foreach ($number in 1..20) { $open.SetValue("written-$number", "first-$number"); $open.SetValue("written-$number", "second-$number") }
        $open.SetValue('written-path', '%TEMP%\x', 'ExpandString')
        $removed = $open.CreateSubKey('removed')
        $open.DeleteSubKey('removed')
        $refused = $false
        try { $removed.SetValue('written-refused', 'x') } catch { $refused = $true } finally { $removed.Dispose() }
        Assert $refused 'Windows refuses to write into a deleted key'
        $open.SetValue('written-last', 1)
    }
    finally { $open.Dispose() }
    $expected = @(1..20 | ForEach-Object { "written-$_=first-$_", "written-$_=second-$_" }) + 'written-path=%TEMP%\x' + 'written-last=1' | Sort-Object
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $found = @()
    do {
        Start-Sleep -Seconds 5
        $complete = $found.Count -ge $expected.Count
        $found = @(Get-WinFIMLogEvent -StartTime $writtenAt -Id 7787 | Where-Object { $_.Fields.TargetObject -like "$regPath\written-*" -or $_.Fields.TargetObject -like "$regPath\removed\*" } |
            ForEach-Object { "$($_.Fields.ValueName)=$($_.Fields.Details)" } | Sort-Object)
    } while (-not $complete -and (Get-Date) -lt $deadline)
    Write-Host "Written values that differ: $(Compare-Object $expected $found | ForEach-Object { "$($_.InputObject) $($_.SideIndicator)" })"
    Assert (($found -join '|') -eq ($expected -join '|')) 'a registry finding shows the value that its call wrote'

    # Windows reports a changed value under the real path of its key. The key must also be found when
    # the configured path contains a registry link, and be reported under the configured path.
    $userSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    if (-not (Test-Path 'HKCU:\Software\Classes\mscfile')) { $newClass = 'HKCU:\Software\Classes\mscfile' }
    $linked = [ordered]@{
        $schannel = 'the current control set'
        "HKU\$userSid\Software\Classes\mscfile\shell\open\command" = 'the classes of a user'
        'HKU\S-1-5-18\Software\Microsoft\Windows\CurrentVersion\Run' = 'the system account'
    }
    $linkedAt = Get-Date
    foreach ($key in $linked.Keys) {
        & reg.exe add $key /v $createdKey /d link /f | Out-Null
        & reg.exe delete $key /v $createdKey /f | Out-Null
    }
    $expected = @($linked.Keys | ForEach-Object { "7787 $_\$createdKey"; "7788 $_\$createdKey" } | Sort-Object)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $found = @()
    do {
        Start-Sleep -Seconds 5
        $complete = -not ($expected | Where-Object { $_ -notin $found })
        $found = @(Get-WinFIMLogEvent -StartTime $linkedAt -Id 7787, 7788 | Where-Object { $_.Fields.ValueName -eq $createdKey } |
            ForEach-Object { "$($_.Id) $($_.Fields.TargetObject)" } | Sort-Object)
    } while (-not $complete -and (Get-Date) -lt $deadline)
    Write-Host "Linked keys: $($found -join '; ')"
    foreach ($key in $linked.Keys) {
        $own = @($found | Where-Object { $_ -like "* $key\*" })
        Write-Host "  $($linked[$key]): $($own.Count) of 2 events"
    }
    Assert (($found -join '|') -eq ($expected -join '|')) 'a change is reported once, under the configured path, when that path contains a registry link'

    # A file change must name who made it: a running program completely, and a program that has
    # already ended at least by name.
    $byThis = Join-Path $env:SystemRoot "System32\winfimlog-by-this-$([Guid]::NewGuid().ToString('N')).txt"
    $byChild = Join-Path $env:SystemRoot "System32\winfimlog-by-child-$([Guid]::NewGuid().ToString('N')).txt"
    $writtenAt = Get-Date
    [IO.File]::WriteAllText($byThis, 'this process')
    # Reading the file right after must not blame the reader.
    & cmd.exe /c "type $byThis" | Out-Null
    & cmd.exe /c "echo child> $byChild"
    $me = [Security.Principal.WindowsIdentity]::GetCurrent()
    $self = Get-Process -Id $PID
    $written = (Wait-FileEvent $byThis 7776 $writtenAt).Fields
    $child = (Wait-FileEvent $byChild 7776 $writtenAt).Fields
    foreach ($f in $written, $child) {
        Write-Host ("Attribution: " + (('AttributionStatus', 'AttributionMethod', 'AttributionConfidence', 'AttributionMissingReason', 'ProcessId', 'ProcessName', 'Image', 'UserSid', 'User' | ForEach-Object { "$_=$($f[$_])" }) -join '; '))
    }
    Assert ($written.AttributionStatus -eq 'Attributed' -and $written.AttributionConfidence -eq 'High' -and $written.ProcessId -eq $PID) 'a file change is attributed to its process'
    Assert ($written.ProcessName -eq $self.Name -and $written.Image -eq $self.Path) 'a file change names the program and its path'
    Assert ($written.UserSid -eq $me.User.Value -and $written.User -eq $me.Name) 'a file change names the user'
    Assert ($child.ProcessName -eq 'cmd') 'a file change by a program that has ended names the program'

    # Different programs can change, rename and delete the same file within seconds. Each finding must
    # name its own program. The changes of the last file are too quick to be handled one by one.
    $shared = Join-Path $env:SystemRoot "System32\winfimlog-shared-$([Guid]::NewGuid().ToString('N'))"
    $sharedAt = Get-Date
    $ids = @{}
    function Invoke-Cmd([string]$Step, [string]$Command) {
        $process = Start-Process cmd.exe -ArgumentList '/c', $Command -PassThru -Wait -WindowStyle Hidden
        $ids[$Step] = $process.Id
    }
    foreach ($pause in 3, 0) {
        $path = "$shared-$pause"
        [IO.File]::WriteAllText("$path.txt", 'x'); $ids["7776 $path.txt"] = $PID
        Start-Sleep $pause
        Invoke-Cmd "7777 $path-new.txt" "ren `"$path.txt`" `"$(Split-Path "$path-new.txt" -Leaf)`""
        Start-Sleep $pause
        Invoke-Cmd "7778 $path-new.txt" "del `"$path-new.txt`""
    }
    # Windows itself writes a copied file to the disk.
    Invoke-Cmd "7776 $shared-big.txt" "copy `"$env:SystemRoot\explorer.exe`" `"$shared-big.txt`""
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        Start-Sleep -Seconds 2
        $events = @(Get-WinFIMLogEvent -StartTime $sharedAt -Id 7776, 7777, 7778 | Where-Object { $ids.ContainsKey("$($_.Id) $($_.Fields.TargetFilename)") } | Sort-Object RecordId)
        $missing = @($ids.Keys | Where-Object { $_ -notin ($events | ForEach-Object { "$($_.Id) $($_.Fields.TargetFilename)" }) })
    } while ($missing -and (Get-Date) -lt $deadline)
    foreach ($event in $events) {
        $fields = $event.Fields
        Write-Host "$($event.Id) $(Split-Path $fields.TargetFilename -Leaf): $($fields.ProcessName) $($fields.ProcessId), expected $($ids["$($event.Id) $($fields.TargetFilename)"]), $($fields.AttributionConfidence) $($fields.AttributionMissingReason)"
    }
    $wrong = @($events | Where-Object { $_.Fields.ProcessId -ne $ids["$($_.Id) $($_.Fields.TargetFilename)"] -or $_.Fields.AttributionConfidence -ne 'High' })
    Assert (-not $missing -and -not $wrong) 'each change of a shared file names the program that made it'

    # A program can end before anyone can ask Windows about its user, so the user must come from the
    # event of its start. The task runs as another account, which shows that the user is not assumed.
    $ended = "winfimlog-ended-$([Guid]::NewGuid().ToString('N'))"
    $endedPath = Join-Path $env:SystemRoot "System32\$ended"
    $endedAt = Get-Date
    foreach ($number in 1..20) { & cmd.exe /c "echo ended> $endedPath-$number.txt" }
    $task = $ended
    [void](Register-ScheduledTask -TaskName $task -User 'S-1-5-18' -Action (New-ScheduledTaskAction -Execute 'cmd.exe' -Argument "/c echo system> $endedPath-system.txt & reg add $regPath /v $ended-system /d x /f"))
    Start-ScheduledTask -TaskName $task
    $system = (Wait-FileEvent "$endedPath-system.txt" 7776 $endedAt).Fields
    Write-Host "Other account: ProcessName=$($system.ProcessName); UserSid=$($system.UserSid); User=$($system.User)"
    foreach ($number in 1..20) { [void](Wait-FileEvent "$endedPath-$number.txt" 7776 $endedAt) }
    $events = @(Get-WinFIMLogEvent -StartTime $endedAt -Id 7776 | Where-Object { $_.Fields.TargetFilename -like "$endedPath-*" -and $_.Fields.TargetFilename -notlike '*-system.txt' })
    $named = @($events | Where-Object { $_.Fields.ProcessName -eq 'cmd' -and $_.Fields.UserSid -eq $me.User.Value -and $_.Fields.User -eq $me.Name })
    Write-Host "Ended programs with their user: $($named.Count) of $($events.Count) events for 20 files"
    Assert ($events.Count -eq 20 -and $named.Count -eq 20) 'a file change by a program that has ended names the user'
    Assert ($system.ProcessName -eq 'cmd' -and $system.UserSid -eq 'S-1-5-18' -and $system.User -eq [Security.Principal.SecurityIdentifier]::new('S-1-5-18').Translate([Security.Principal.NTAccount]).Value) 'a file change by another account names that account'

    # The same applies to registry changes.
    foreach ($number in 1..20) { & reg.exe add $regPath /v "$ended-$number" /d x /f | Out-Null }
    $expected = @(1..20 | ForEach-Object { "$ended-$_ reg $($me.User.Value) $($me.Name) Attributed" }) + "$ended-system reg S-1-5-18 $($system.User) Attributed" | Sort-Object
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        Start-Sleep -Seconds 2
        $found = @(Get-WinFIMLogEvent -StartTime $endedAt -Id 7787 | Where-Object { $_.Fields.ValueName -like "$ended-*" } |
            ForEach-Object { "$($_.Fields.ValueName) $($_.Fields.ProcessName) $($_.Fields.UserSid) $($_.Fields.User) $($_.Fields.AttributionStatus)" } | Sort-Object)
    } while ($found.Count -lt $expected.Count -and (Get-Date) -lt $deadline)
    Write-Host "Registry changes with a wrong or missing user: $(Compare-Object $expected $found | ForEach-Object { "$($_.InputObject) $($_.SideIndicator)" })"
    Assert (($found -join '|') -eq ($expected -join '|')) 'a registry change by a program that has ended names the program and its user'

    # Windows hands over file events with a varying delay. One missed event in a few runs would go
    # unnoticed, so many changes must all be attributed.
    $series = "winfimlog-series-$([Guid]::NewGuid().ToString('N'))"
    $seriesAt = Get-Date
    foreach ($number in 1..40) {
        [IO.File]::WriteAllText((Join-Path $env:SystemRoot "System32\$series-$number.txt"), 'series')
        Start-Sleep -Milliseconds (Get-Random -Minimum 20 -Maximum 400)
    }
    [void](Wait-FileEvent (Join-Path $env:SystemRoot "System32\$series-40.txt") 7776 $seriesAt)
    $events = @(Get-WinFIMLogEvent -StartTime $seriesAt -Id 7776 | Where-Object { $_.Fields.TargetFilename -like "*$series*" })
    $attributed = @($events | Where-Object { $_.Fields.ProcessId -eq $PID -and $_.Fields.ProcessName -eq $self.Name -and $_.Fields.User -eq $me.Name })
    Write-Host "Attributed: $($attributed.Count) of $($events.Count) events for 40 files"
    Assert ($events.Count -eq 40 -and $attributed.Count -eq 40) 'every file change in a series is attributed'

    # Windows can send attribute and size notifications when a program first opens a compressed system
    # file. Nothing has changed then, so nothing may be reported. The marker is written after the
    # files were opened, so its event shows that their notifications have been handled.
    $system = Join-Path $env:SystemRoot 'System32'
    $opened = @(Get-ChildItem $system -File -Filter *.dll | Get-Random -Count 300 | ForEach-Object FullName)
    $openedAt = Get-Date
    foreach ($path in $opened) { try { [IO.File]::Open($path, 'Open', 'Read', 'ReadWrite,Delete').Dispose() } catch { } }
    $marker = Join-Path $system "winfimlog-marker-$([Guid]::NewGuid().ToString('N')).txt"
    [IO.File]::WriteAllText($marker, 'marker')
    [void](Wait-FileEvent $marker 7776)
    $false7777 = @(Get-WinFIMLogEvent -StartTime $openedAt -Id 7777 | Where-Object { $_.Fields.TargetFilename -in $opened })
    Write-Host "Reported although only opened: $($false7777.Count) of $($opened.Count)"

    $hiddenAt = Get-Date
    [IO.File]::SetAttributes($marker, 'Hidden')
    $hidden = try { Wait-FileEvent $marker 7777 $hiddenAt } catch { $null }
    Assert ([bool]$hidden) 'hiding a file is reported as a change'
    Assert (-not $false7777) 'opening an unchanged system file is not reported as a change'

    # Windows drops an event that is too large without telling the writer, and the outbox would then
    # retry it forever. The service cuts each value at MaximumValueLength. No template has more than
    # six fields that can reach it.
    $largest = "WinFIMLogLargest$([Guid]::NewGuid().ToString('N'))"
    $result = Join-Path $env:RUNNER_TEMP "$largest.txt"
    $arguments = "-NoProfile -Command `"& '$(Join-Path $PSScriptRoot 'write-large-events.ps1')' -RecordId $largest -ValueLength 4096 -ResultPath '$result'`""
    # The default task priority is so low that the service's baseline scan can starve the task.
    $action = New-ScheduledTaskAction -Execute (Get-Process -Id $PID).Path -Argument $arguments
    Register-ScheduledTask $largest -Action $action -User SYSTEM -RunLevel Highest `
        -Settings (New-ScheduledTaskSettingsSet -Priority 4) | Out-Null
    try {
        Start-ScheduledTask $largest
        $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
        do {
            Start-Sleep -Seconds 1
            $record = Get-WinEvent -LogName $channel -FilterXPath "*[EventData[Data[@Name='RecordId']='$largest-4096']]" -ErrorAction SilentlyContinue
        } until ($record -or (Get-Date) -ge $deadline)
        Get-Content $result | Out-Host
    }
    finally { Unregister-ScheduledTask $largest -Confirm:$false }
    Assert ([bool]$record) 'the largest possible event is stored'
    $stored = Get-WinFIMLogFields $record
    Assert ($stored.Count -eq 26 -and $stored.TargetFilename.Length -eq 4096 -and $stored.User.Length -eq 4096) 'the largest event is complete'

    # Events are evidence, so ordinary users must not be able to write them. Administrators can:
    # Windows does not enforce the channel permission against them.
    $forgery = Join-Path $env:PUBLIC "$largest.ps1"
    Set-Content $forgery @"
param(`$Name)
try { New-WinEvent -ProviderName $provider -Id 7780 -Version 1 -Payload 'time', "$largest-`$Name", 'c', 'm', 'e' -ErrorAction Stop; `$result = 'accepted' } catch { `$result = "refused: `$_" }
"`$([Security.Principal.WindowsIdentity]::GetCurrent().Name) `$result" | Set-Content "$forgery.`$Name.txt"
"@
    $password = ConvertTo-SecureString "$([Guid]::NewGuid())aA1!" -AsPlainText -Force
    New-LocalUser WinFIMLogForger -Password $password | Out-Null
    try {
        Add-LocalGroupMember -SID S-1-5-32-545 -Member WinFIMLogForger -ErrorAction SilentlyContinue
        $credential = [pscredential]::new("$env:COMPUTERNAME\WinFIMLogForger", $password)
        $shell = (Get-Process -Id $PID).Path
        Start-Process $shell -Credential $credential -WorkingDirectory $env:PUBLIC -Wait -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File $forgery user"
    }
    finally { Remove-LocalUser WinFIMLogForger }
    Start-Sleep -Seconds 3
    # Without this file the attempt did not run and would prove nothing.
    Write-Host "Forgery attempt: $(Get-Content "$forgery.user.txt" -ErrorAction Stop)"
    $forged = Get-WinEvent -LogName $channel -FilterXPath "*[EventData[Data[@Name='RecordId']='$largest-user']]" -ErrorAction SilentlyContinue
    Remove-Item "$forgery*"
    Assert (-not $forged) 'an ordinary user cannot write events'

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
    # Another program may have used the key in the meantime.
    $key = Get-Item $run -ErrorAction SilentlyContinue
    $byThis, $byChild | Where-Object { $_ } | Remove-Item -Force -ErrorAction SilentlyContinue
    if ($newClass) { Remove-Item $newClass -Recurse -Force -ErrorAction SilentlyContinue }
    if ($linkPath) { & reg.exe delete $linkPath /f 2>&1 | Out-Null }
    if ($createdKey) { Remove-Item "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run\$createdKey" -Recurse -Force -ErrorAction SilentlyContinue }
    if ($task) { Unregister-ScheduledTask -TaskName $task -Confirm:$false -ErrorAction SilentlyContinue }
    if ($ended) { Remove-Item (Join-Path $env:SystemRoot "System32\$ended-*.txt") -Force -ErrorAction SilentlyContinue }
    if ($shared) { Remove-Item "$shared*" -Force -ErrorAction SilentlyContinue }
    if ($series) { Remove-Item (Join-Path $env:SystemRoot "System32\$series-*.txt") -Force -ErrorAction SilentlyContinue }
    if ($marker) { Remove-Item $marker -Force -ErrorAction SilentlyContinue }
    if ($createdRun -and $key -and -not $key.ValueCount -and -not $key.SubKeyCount) { Remove-Item $run -ErrorAction SilentlyContinue }
}
