#Requires -RunAsAdministrator
# Checks that an upgrade and an uninstall work while another program shows events of WinFIMLog, and
# on a host whose policy allows only signed scripts.
# Windows loads the event provider DLL into such a program and keeps it until the program ends.
param([Parameter(Mandatory)][string]$Executable)
$ErrorActionPreference = 'Stop'
$package = $Executable
$directory = Join-Path $env:ProgramFiles 'WinFIMLog'
$library = Join-Path $directory 'WinFIMLog.EventProvider.dll'

function Assert([bool]$Condition, [string]$Message) { if (-not $Condition) { throw "FAILED: $Message" }; Write-Host "ok: $Message" }
function Test-InUse([string]$Path) {
    try { [IO.File]::Open($Path, 'Open', 'ReadWrite', 'None').Dispose(); return $false }
    catch { return $true }
}
# Live monitoring must work after an upgrade too. VMware Tools and many installers register files for
# deletion at the restart, which Windows stores in a monitored value.
Add-Type -Namespace WinFIMLogTest -Name Files -MemberDefinition '[DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool MoveFileExW(string from, string to, uint flags);'
. (Join-Path $PSScriptRoot 'WinFIMLogEvents.ps1')
function Assert-LiveRegistry([string]$When) {
    $schannel = 'HKLM:\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL'
    $name = "winfimlog-live-$([Guid]::NewGuid().ToString('N'))"
    $since = Get-Date
    $deadline = $since.AddSeconds(90)
    $found = @()
    $registered = @()
    try {
        while ((Get-Date) -lt $deadline -and $found.Count -lt 2) {
            # Repeated, because monitoring starts some seconds after the service.
            Set-ItemProperty $schannel $name (Get-Date).Ticks
            $file = New-TemporaryFile
            # PowerShell would pass $null as an empty text, which Windows refuses.
            if (-not [WinFIMLogTest.Files]::MoveFileExW($file.FullName, [NullString]::Value, 4)) { throw 'Windows did not register the deletion.' }
            $registered += $file.Name
            Start-Sleep -Seconds 5
            $events = @(Get-WinFIMLogEvent -StartTime $since -Id 7786, 7787 | Where-Object {
                    $details = $_.Fields.Details
                    $_.Fields.ValueName -eq $name -or ($_.Fields.ValueName -eq 'PendingFileRenameOperations' -and ($registered | Where-Object { $details -like "*$_*" }))
                })
            $found = @($events | ForEach-Object { $_.Fields.ValueName } | Sort-Object -Unique)
        }
        $events | Select-Object -First 4 | ForEach-Object { Write-Host "  $($_.Id) $($_.Fields.TargetObject) by $($_.Fields.ProcessName)" }
        Write-Host "Live registry ${When}: $($found -join ', ') after $([int]((Get-Date) - $since).TotalSeconds) s"
    }
    finally { Remove-ItemProperty $schannel $name -ErrorAction SilentlyContinue }
    Assert ($found.Count -eq 2) "live registry monitoring works $When"
}
function Invoke-Installer([string[]]$Arguments) {
    # The output of a native program must not become the result of the function.
    $script:output = (& $Executable @Arguments 2>&1 | Out-String).Trim()
    Write-Host $script:output
    return $LASTEXITCODE
}

$policy = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\PowerShell'
$policyExisted = Test-Path $policy
if ($policyExisted -and @((Get-Item $policy).Property | Where-Object { $_ -in 'EnableScripts', 'ExecutionPolicy' }).Count) { throw 'This host already has a PowerShell execution policy.' }

Assert-LiveRegistry 'before the upgrade'
# The number that Windows gives each event, with its time.
function Get-RecordedEvent { Get-WinEvent -LogName $WinFIMLogChannel | ForEach-Object { "$($_.RecordId) $($_.TimeCreated.Ticks)" } }
$recorded = @(Get-RecordedEvent)

$ready = Join-Path ([IO.Path]::GetTempPath()) "winfimlog-reader-$([Guid]::NewGuid().ToString('N')).txt"
# Windows loads the texts of a provider as an image resource (0x20) and data file (0x2).
$script = @"
Add-Type -Namespace Test -Name Native -MemberDefinition '[DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);'
if ([Test.Native]::LoadLibraryExW('$library', [IntPtr]::Zero, 0x22) -eq [IntPtr]::Zero) { exit 1 }
Set-Content '$ready' loaded
Start-Sleep 600
"@
$reader = Start-Process pwsh -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-EncodedCommand',
    ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($script)))
try {
    for ($wait = 0; -not (Test-Path $ready) -and $wait -lt 60; $wait++) { Start-Sleep -Seconds 1 }
    Assert (Test-Path $ready) 'another program loaded the event provider'
    Assert (Test-InUse $library) 'Windows does not let the file be overwritten'

    if (-not $policyExisted) { New-Item $policy -Force | Out-Null }
    New-ItemProperty $policy -Name EnableScripts -Value 1 -PropertyType DWord -Force | Out-Null
    New-ItemProperty $policy -Name ExecutionPolicy -Value AllSigned -Force | Out-Null
    # Versions up to 0.2.2 installed scripts.
    $scripts = 'install-event-channels.ps1', 'uninstall-event-channels.ps1' | ForEach-Object { Join-Path $directory $_ }
    $scripts | ForEach-Object { Set-Content -LiteralPath $_ -Value 'exit 1' }

    Assert ((Invoke-Installer 'install', '--start') -eq 0) 'the upgrade succeeds'
    Assert ($output -match 'Close Event Viewer') 'the upgrade says which programs show old event texts'
    Assert ((Invoke-Installer 'install', '--start', '--quiet') -eq 0) 'the quiet installation succeeds'
    Assert ($output -eq '') 'the quiet installation writes nothing'
    # Windows needs a moment to close the previous event channel.
    foreach ($repeat in 1..3) { Assert ((Invoke-Installer 'install', '--start') -eq 0) 'another installation right after succeeds' }
    Assert (-not ($scripts | Where-Object { Test-Path -LiteralPath $_ })) 'the upgrade removes the scripts of older versions'
    Assert ((& wevtutil.exe ep) -contains 'DeltaZulu-WinFIMLog-Monitor') 'the event provider is registered'
    (Get-Service WinFIMLog).WaitForStatus('Running', [TimeSpan]::FromSeconds(60))
    Assert ((Get-Service WinFIMLog).Status -eq 'Running') 'the service runs after the upgrade'
    Assert (-not (Test-InUse $library)) 'the event provider was replaced'
    Assert-LiveRegistry 'after the upgrades'
    $now = [Collections.Generic.HashSet[string]]::new([string[]]@(Get-RecordedEvent))
    $lost = @($recorded | Where-Object { -not $now.Contains($_) })
    Write-Host "Events before the upgrades: $($recorded.Count), lost: $($lost.Count)"
    Assert ($recorded.Count -gt 0 -and $lost.Count -eq 0) 'the upgrades keep all recorded events'

    # The events are evidence, so they stay unless their removal is requested.
    $fieldNames = (Get-WinFIMLogEvent -Id 7787 -MaxEvents 1).Fields.Keys | Sort-Object
    Assert ((Invoke-Installer 'uninstall') -eq 0) 'the uninstall without options succeeds'
    Assert ($output -match '--remove-events') 'the uninstall says where the events are'
    $log = Join-Path $env:SystemRoot 'System32\winevt\Logs\DeltaZulu-WinFIMLog-Monitor%4Operational.evtx'
    $kept = Get-WinEvent -Path $log -FilterXPath '*[System[EventID=7787]]' -MaxEvents 1
    $names = (Get-WinFIMLogFields $kept).Keys | Sort-Object
    Assert ($names.Count -eq 23 -and -not (Compare-Object $names $fieldNames)) 'the events keep their named fields without an installation'
    Assert ((Invoke-Installer 'install', '--start') -eq 0) 'the new installation succeeds'
    (Get-Service WinFIMLog).WaitForStatus('Running', [TimeSpan]::FromSeconds(60))
    Assert ((Get-Service WinFIMLog).Status -eq 'Running') 'the service runs after the new installation'
    $now = [Collections.Generic.HashSet[string]]::new([string[]]@(Get-RecordedEvent))
    $lost = @($recorded | Where-Object { -not $now.Contains($_) })
    Write-Host "Events before the uninstall: $($recorded.Count), lost: $($lost.Count)"
    Assert ($lost.Count -eq 0) 'an uninstall keeps all recorded events'

    # The installed program also removes its own file, which is in use too.
    $Executable = Join-Path $directory (Split-Path $Executable -Leaf)
    Assert ((Invoke-Installer 'uninstall', '--remove-files', '--remove-events') -eq 0) 'the uninstall succeeds'
    Assert ($output -match 'Close Event Viewer') 'the uninstall says which programs to close'
    Assert (-not (Get-Service WinFIMLog -ErrorAction SilentlyContinue)) 'the service is removed'
    Assert ((& wevtutil.exe ep) -notcontains 'DeltaZulu-WinFIMLog-Monitor') 'the event provider is removed'
    Assert (-not [Diagnostics.EventLog]::SourceExists('WinFIMLog')) 'the event source is removed'
    $left = @(Get-ChildItem $directory -File -Recurse | ForEach-Object Name)
    Write-Host "Left until the restart: $($left -join ', ')"
    Assert ($left -like 'WinFIMLog.EventProvider.dll.*.old' -and -not ($left -notlike '*.old')) 'only files in use remain, under another name'
    $pending = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager').PendingFileRenameOperations
    Write-Host "Registered for the restart: $($pending -join ' | ')"
    foreach ($path in @($left | ForEach-Object { Join-Path $directory $_ }) + $directory) {
        # Newer versions of Windows can put a marker before the path.
        Assert ([bool]($pending | Where-Object { $_.EndsWith("\??\$path", 'OrdinalIgnoreCase') })) "Windows deletes '$path' at the restart"
    }
}
finally {
    if ($policyExisted) { Remove-ItemProperty $policy -Name EnableScripts, ExecutionPolicy -ErrorAction SilentlyContinue }
    else { Remove-Item $policy -Recurse -Force -ErrorAction SilentlyContinue }
    $reader | Stop-Process -Force -PassThru -ErrorAction SilentlyContinue | Wait-Process -Timeout 30 -ErrorAction SilentlyContinue
    Remove-Item $ready -Force -ErrorAction SilentlyContinue
}

# A failure is one readable message, also with --quiet, and an exit code.
$Executable = $package
Assert ((Invoke-Installer 'install', '--quiet', '--install-dir', "$env:SystemRoot\explorer.exe") -eq 1) 'a failed installation has exit code 1'
Assert ($output -match '^WinFIMLog could not be installed' -and $output -notmatch 'Unhandled|\n\s+at ') 'a failed installation gives a readable message'

Write-Host 'Installer test with files in use passed.' -ForegroundColor Green
# Without this, the exit code of the failed installation would decide the step.
exit 0
