#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WinFIMLogEvents.ps1')
$start = Get-Date
$policy = 'HKLM:\SOFTWARE\Policies\WinFIMLog'
$preference = 'HKLM:\SOFTWARE\WinFIMLog'
$config = if ((Get-ItemProperty $policy -Name MonitoredPaths -ErrorAction SilentlyContinue).MonitoredPaths) { $policy } else { $preference }
$configured = (Get-ItemProperty $config -Name MonitoredPaths).MonitoredPaths |`
  ForEach-Object { [Environment]::ExpandEnvironmentVariables($_) } |`
  Where-Object { $_ -notmatch '\*' -and (Test-Path $_ -PathType Container) } | Select-Object -First 1
if (-not $configured) { throw 'No existing, non-wildcard MonitoredPaths entry is available for the smoke test.' }
$root = $configured
$file = Join-Path $root "winfimlog-phase1-$([Guid]::NewGuid()).txt"
$copy = Join-Path $root "winfimlog-phase1-copy-$([Guid]::NewGuid()).txt"
$renamed = Join-Path $root "winfimlog-phase1-renamed-$([Guid]::NewGuid()).txt"
New-Item -ItemType File -Force $file | Out-Null
Start-Sleep -Milliseconds 750
Set-Content $file ([Guid]::NewGuid().ToString())
Start-Sleep -Milliseconds 750
Copy-Item $file $copy
Start-Sleep -Milliseconds 750
Move-Item $file $renamed
Start-Sleep -Milliseconds 750
& icacls.exe $renamed /inheritance:d | Out-Null
if ($LASTEXITCODE) { throw "Could not change the smoke file ACL: $LASTEXITCODE" }
Start-Sleep -Milliseconds 750
Remove-Item $renamed,$copy -Force
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$name = 'WinFIMLogPhase1Smoke'
# reg.exe exits before attribution enrichment, exercising the unavailable
# short-lived-process path without suppressing the registry observation.
$nativeRun = 'HKCU\Software\Microsoft\Windows\CurrentVersion\Run'
$writer = Start-Process reg.exe -ArgumentList @('add', $nativeRun, '/v', $name, '/t', 'REG_SZ', '/d', '"cmd.exe /c exit"', '/f') -Wait -PassThru -WindowStyle Hidden
if ($writer.ExitCode -ne 0) { throw "Short-lived registry writer exited with $($writer.ExitCode)." }
Start-Sleep -Milliseconds 750
$child = "$nativeRun\WinFIMLogPhase1-$([Guid]::NewGuid().ToString('N'))"
& reg.exe add $child /f | Out-Null
if ($LASTEXITCODE) { throw "Registry key creation exited with $LASTEXITCODE." }
& reg.exe add $child /v Enabled /t REG_DWORD /d 1 /f | Out-Null
if ($LASTEXITCODE) { throw "Registry value modification exited with $LASTEXITCODE." }
Start-Sleep -Milliseconds 750
& reg.exe delete $child /f | Out-Null
if ($LASTEXITCODE) { throw "Registry key deletion exited with $LASTEXITCODE." }
Start-Sleep -Seconds 3
Remove-ItemProperty -Path $run -Name $name -ErrorAction SilentlyContinue
# Events wait in a queue behind those of other changes. The removal of the copy is the last file change.
$deadline = (Get-Date).AddMinutes(5)
do {
  Start-Sleep -Seconds 3
  $events = @(Get-WinFIMLogEvent -StartTime $start -Id 7776,7777,7778,7786,7787,7788)
  $last = $events | Where-Object { $_.Id -eq 7778 -and $_.Fields.TargetFilename -eq $copy }
} until (($last -and $events.Id -contains 7788) -or (Get-Date) -ge $deadline)
$events | Where-Object { $_.Id -ge 7780 -or $_.Fields.TargetFilename -like '*winfimlog-phase1*' } | Select-Object TimeCreated, Id, Message | Format-Table -Wrap
$found = @($events.Id | Sort-Object -Unique)
$missing = @(7776,7777,7778,7786,7787,7788 | Where-Object { $_ -notin $found })
if ($missing.Count) { throw "Phase 1 smoke test missed event IDs: $($missing -join ', '). Verify the smoke directory and HKCU Run key are monitored." }
foreach ($record in $events) {
  $object = if ($record.Id -lt 7780) { $record.Fields.TargetFilename } else { $record.Fields.TargetObject }
  if (-not $object -or -not $record.Fields.RecordId -or $record.Version -ne 1) { throw "Event $($record.Id) does not follow the version 1 contract." }
  if (-not $record.Message.Contains($object)) { throw "The readable text of event $($record.Id) does not name the changed object." }
}
$rename = $events | Where-Object { $_.Id -eq 7777 -and $_.Fields.Operation -eq 'RenamedOrMoved' -and $_.Fields.PreviousFilename -eq $file -and $_.Fields.TargetFilename -eq $renamed -and $_.Fields.RenameCorrelationMethod -eq 'RuntimeAdjacentBufferPair' -and $_.Fields.RenameCorrelationConfidence -eq 'Low' }
if (-not $rename) { throw 'The filesystem rename/move did not retain its old and new paths in event 7777.' }
$created = $events | Where-Object { $_.Id -eq 7776 -and $_.Fields.TargetFilename -eq $copy -and $_.Fields.Operation -eq 'Created' }
if (-not $created) { throw 'The copied destination was not written as filesystem creation event 7776.' }
$acl = $events | Where-Object { $_.Id -eq 7777 -and $_.Fields.TargetFilename -eq $renamed -and $_.Fields.CurrentAcl -and $_.Fields.CurrentAcl -ne $_.Fields.PreviousAcl }
if (-not $acl) { throw 'The ACL-only modification was not written with current and previous ACL evidence.' }
$deleted = $events | Where-Object { $_.Id -eq 7778 -and $_.Fields.TargetFilename -eq $copy -and $_.Fields.ObjectType -eq 'File' -and $_.Fields.PreviousSizeBytes }
if (-not $deleted) { throw 'The deletion did not recover file type and size from the previous projection.' }
Write-Host 'Phase 1 smoke test passed.' -ForegroundColor Green
