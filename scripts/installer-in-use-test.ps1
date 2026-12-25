#Requires -RunAsAdministrator
# Checks that an upgrade and an uninstall work while another program shows events of WinFIMLog.
# Windows loads the event provider DLL into such a program and keeps it until the program ends.
param([Parameter(Mandatory)][string]$Executable)
$ErrorActionPreference = 'Stop'
$directory = Join-Path $env:ProgramFiles 'WinFIMLog'
$library = Join-Path $directory 'WinFIMLog.EventProvider.dll'

function Assert([bool]$Condition, [string]$Message) { if (-not $Condition) { throw "FAILED: $Message" }; Write-Host "ok: $Message" }
function Test-InUse([string]$Path) {
    try { [IO.File]::Open($Path, 'Open', 'ReadWrite', 'None').Dispose(); return $false }
    catch { return $true }
}
function Invoke-Installer([string[]]$Arguments) {
    # The output of a native program must not become the result of the function.
    & $Executable @Arguments 2>&1 | Out-Host
    return $LASTEXITCODE
}

$ready = Join-Path ([IO.Path]::GetTempPath()) "winfimlog-reader-$([Guid]::NewGuid().ToString('N')).txt"
$reader = Start-Process pwsh -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-Command',
    "(Get-WinEvent -LogName DeltaZulu-WinFIMLog-Monitor/Operational -MaxEvents 5).Message | Set-Content '$ready'; Start-Sleep 600"
try {
    for ($wait = 0; -not (Test-Path $ready) -and $wait -lt 60; $wait++) { Start-Sleep -Seconds 1 }
    Start-Sleep -Seconds 1
    Assert ((Test-Path $ready) -and (Test-InUse $library)) 'another program uses the event provider'

    Assert ((Invoke-Installer 'install', '--start') -eq 0) 'the upgrade succeeds'
    Assert ((Get-Service WinFIMLog).Status -in 'Running', 'StartPending') 'the service runs after the upgrade'
    Assert (-not (Test-InUse $library)) 'the event provider was replaced'

    Assert ((Invoke-Installer 'uninstall', '--remove-files') -eq 0) 'the uninstall succeeds'
    Assert (-not (Get-Service WinFIMLog -ErrorAction SilentlyContinue)) 'the service is removed'
    $left = @(Get-ChildItem $directory -File -Recurse -ErrorAction SilentlyContinue | Where-Object Name -notlike '*.old')
    Assert ($left.Count -eq 0) 'only files in use remain, under another name'
}
finally {
    $reader | Stop-Process -Force -ErrorAction SilentlyContinue
    Remove-Item $ready -Force -ErrorAction SilentlyContinue
}
Write-Host 'Installer test with files in use passed.' -ForegroundColor Green
