#Requires -RunAsAdministrator
# Checks the installed event provider on a real host: registration, named fields, readable
# text, and that nothing is lost while the channel is disabled.
param([int]$TimeoutSeconds = 90)
$ErrorActionPreference = 'Stop'
$provider = 'DeltaZulu-WinFIMLog-Monitor'
$channel = "$provider/Operational"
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
function Get-Fields($Record) {
    $fields = @{}
    foreach ($data in ([xml]$Record.ToXml()).Event.EventData.Data) { $fields[$data.Name] = [string]$data.'#text' }
    $fields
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
    $fields = Get-Fields $plain
    Write-Host ($plain.ToXml())
    Write-Host "MESSAGE: $($plain.Message)"
    Assert ($fields.Count -eq 21) 'event has all 21 named fields'
    Assert ($fields.TargetObject -match '^HKU\\.+\\Run\\' -and $fields.TargetObject.EndsWith("\$($names[0])") -and $fields.Details.StartsWith('"C:\up.exe" --silent')) 'key and data are stored as written'
    Assert ($fields.EvidenceMissingReason -eq '' -and $fields.RecordId -ne '') 'a missing value is empty'
    Assert ($fields.Image -eq (Get-Process -Id $PID).Path) 'Image is the full path of this process'
    Assert ($plain.Message -match '^Registry modified: .+ \(user: .*, process: .*, PID: \d+\)$') 'readable text is rendered from the fields'

    Set-ItemProperty $run $names[1] ("x`nUsername: SYSTEM" + ('A' * 40000))
    $hostile = Get-Fields (Wait-RegistryEvent $names[1])
    Assert ($hostile.Details.StartsWith('x\u000AUsername: SYSTEM') -and $hostile.Details.EndsWith(']')) 'line break is escaped and oversized data is marked as truncated'
    Assert ($hostile.ProcessId -match '^\d+$') 'fields after hostile data keep their position'

    & wevtutil.exe sl $channel /e:false
    if ($LASTEXITCODE) { throw "Could not disable the channel: $LASTEXITCODE" }
    Set-ItemProperty $run $names[2] 'written while disabled'
    Start-Sleep -Seconds 20
    Assert (-not (Find-RegistryEvent $names[2])) 'nothing is recorded while the channel is disabled'
    & wevtutil.exe sl $channel /e:true
    if ($LASTEXITCODE) { throw "Could not enable the channel: $LASTEXITCODE" }
    Assert ([bool](Wait-RegistryEvent $names[2])) 'the outbox kept the event and delivered it later'
    Write-Host 'Event provider test passed.' -ForegroundColor Green
}
finally {
    & wevtutil.exe sl $channel /e:true
    foreach ($name in $names) { Remove-ItemProperty $run $name -ErrorAction SilentlyContinue }
}
