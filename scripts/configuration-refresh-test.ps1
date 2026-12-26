#Requires -RunAsAdministrator
# An invalid setting must be reported, and later valid changes must still be applied.
param([string]$ServiceName = 'WinFIMLog', [int]$TimeoutSeconds = 90)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WinFIMLogEvents.ps1')
$preferences = 'HKLM:\SOFTWARE\WinFIMLog'
$names = 'ScopeReresolutionInterval', 'WatcherBufferSizeKB', 'HeartbeatInterval'
$policy = Get-ItemProperty 'HKLM:\SOFTWARE\Policies\WinFIMLog' -ErrorAction SilentlyContinue
if ($policy -and ($names | Where-Object { $policy.PSObject.Properties[$_] })) { throw 'A policy sets one of the tested values.' }
$original = @{}
foreach ($name in $names) { $original[$name] = (Get-ItemProperty $preferences -Name $name).$name }

function Wait-Event([datetime]$After, [int]$Id, [scriptblock]$Condition, [string]$Description) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $event = Get-WinFIMLogEvent -StartTime $After -Id $Id | Where-Object $Condition | Select-Object -First 1
        if ($event) { Write-Host "$Id $($event.Message)"; return }
        Start-Sleep -Seconds 2
    } while ((Get-Date) -lt $deadline)
    throw "Timed out waiting for $Description."
}

try {
    Set-ItemProperty $preferences -Name ScopeReresolutionInterval -Value 10
    Set-ItemProperty $preferences -Name HeartbeatInterval -Value 30
    $start = Get-Date
    Restart-Service $ServiceName
    Wait-Event $start 7790 { $true } 'the first heartbeat'

    $start = Get-Date
    Set-ItemProperty $preferences -Name WatcherBufferSizeKB -Value 5
    Wait-Event $start 7791 { $_.Fields.Source -eq 'Configuration' -and $_.Fields.Reason -match 'WatcherBufferSizeKB' } `
        'the report of the invalid setting'

    $start = Get-Date
    Set-ItemProperty $preferences -Name WatcherBufferSizeKB -Value $original.WatcherBufferSizeKB
    Set-ItemProperty $preferences -Name HeartbeatInterval -Value 31
    Wait-Event $start 7794 { $true } 'the valid change after the invalid one'
}
finally {
    foreach ($name in $names) { Set-ItemProperty $preferences -Name $name -Value $original[$name] }
    Restart-Service $ServiceName
}
Write-Host 'Configuration refresh test passed.' -ForegroundColor Green
