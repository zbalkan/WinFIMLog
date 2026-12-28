# WinFIMLog

[![Publish.yml](https://github.com/zbalkan/WinFIMLog/actions/workflows/publish.yml/badge.svg)](https://github.com/zbalkan/WinFIMLog/actions/workflows/publish.yml)

## Overview

WinFIMLog is a Windows service for monitoring critical directories and Registry keys. It finds changes in two ways:

- **Snapshots** run at startup and then every six hours by default. They include files, directories, permissions, the names of alternate data streams, reparse points without following them, and the configured registry keys with their values. Each difference from the previous snapshot is reported as event 7795.
- **Live notifications** report a change within moments, with the process and user when they are known.

WinFIMLog evidence supports, but does not replace, incident investigation. Correlate it with sources such as Sysmon events 2, 9, 11, 12, 13, 14, 15, 23 and 26.

## Installation

Publish the service:

```powershell
dotnet publish .\src\WinFIMLog\WinFIMLog.csproj `
  --configuration Release `
  --runtime win-x64 `
  --self-contained true `
  --output .\publish\win-x64 `
  /p:PublishSingleFile=true `
  /p:PublishReadyToRun=true `
  /p:EnableCompressionInSingleFile=true
```

Install or update the service from an elevated PowerShell prompt:

```powershell
.\publish\win-x64\WinFIMLog.exe install
```

To start the service immediately after installation, add `--start`:

```powershell
.\publish\win-x64\WinFIMLog.exe install --start
```

The default install directory is `%ProgramFiles%\WinFIMLog`. Override it when needed:

```powershell
.\publish\win-x64\WinFIMLog.exe install --install-dir 'C:\Program Files\WinFIMLog'
```

For scripts and CI, add `--quiet` to `install` or `uninstall`. Only errors are then written, and the exit code is 0 on success and 1 on failure:

```powershell
.\publish\win-x64\WinFIMLog.exe install --start --quiet
```

### Uninstall

Stop and delete the service from an elevated PowerShell prompt:

```powershell
.\publish\win-x64\WinFIMLog.exe uninstall
```

The recorded events remain in `%SystemRoot%\System32\winevt\Logs\DeltaZulu-WinFIMLog-Monitor%4Operational.evtx`, and a new installation continues the same log. Add `--remove-events` to delete them as well.

Add `--remove-files` to remove the installed application directory as well, together with `--install-dir` if you installed to another directory. If another program, such as Event Viewer, still uses one of the files, Windows deletes the rest at the next restart.

```powershell
.\publish\win-x64\WinFIMLog.exe uninstall --remove-files --remove-events
```

## Configuration

WinFIMLog works without configuration. It writes its defaults to `HKLM\SOFTWARE\WinFIMLog`, where you can change them. A value under `HKLM\SOFTWARE\Policies\WinFIMLog` takes precedence over the same value there.

For Group Policy, copy `WinFIMLog.admx` and the `en-US` folder from [`ADMX`](ADMX) to `PolicyDefinitions`.

Changes apply after the refresh interval, except `CaptureQueueCapacity`, which needs a restart of the service. In this table, lists are `REG_MULTI_SZ` and all other values are `REG_DWORD`.

| Value | Default | Meaning |
|---|---|---|
| `MonitoredPaths` | See below | Directories to monitor. Variables and the wildcard `*` are allowed |
| `ExcludedPaths` | See below | Directories to leave out |
| `ExcludedExtensions` | `.log`, `.evtx`, `.etl`, `.wal`, `.db-wal`, `.db` | File extensions to leave out |
| `HashLimitMB` | 1024 | Larger files are not hashed |
| `EnableRegistryMonitoring` | 1 | 0 turns registry monitoring off |
| `MonitoredKeys` | See below | Registry keys to monitor |
| `ExcludedKeys` | See below | Registry keys to leave out |
| `FileSystemSnapshotInterval` | 21600 | Seconds between file snapshots, at least 60 |
| `RegistrySnapshotInterval` | 21600 | Seconds between registry snapshots, at least 60 |
| `HeartbeatInterval` | 60 | Seconds between health events. 0 turns them off |
| `ScopeReresolutionInterval` | 30 | Refresh interval of the configuration in seconds, at least 10 |
| `EnableLocalDatabase` | 1 | With 0, live events do not contain the previous hash, size and permissions |
| `TpmIntegrityMode` | 0 | 1 signs the baselines, see [Signed baselines](#signed-baselines) |
| `CaptureQueueCapacity` | 8192 | File notifications held in memory |
| `WatcherBufferSizeKB` | 64 | Windows buffer for file notifications, 8 to 64 |

<details>
<summary>Default directories</summary>

Monitored:

```text
%SystemRoot%\System32
%SystemRoot%\SysWOW64
%ProgramFiles%
%ProgramFiles(x86)%
%PROGRAMDATA%\Microsoft\Windows\Start Menu\Programs\Startup
%SYSTEMDRIVE%\Users\*\Downloads
%SYSTEMDRIVE%\Users\*\Documents\PowerShell
%SYSTEMDRIVE%\Users\*\Documents\WindowsPowerShell
```

Excluded:

```text
%SystemRoot%\System32\winevt
%SystemRoot%\System32\sru
%SystemRoot%\System32\config
%SystemRoot%\System32\catroot2
%SystemRoot%\System32\LogFiles
%SystemRoot%\System32\wbem\Repository
%SystemRoot%\System32\wbem\Logs
%SystemRoot%\System32\WDI\LogFiles
%SystemRoot%\System32\Microsoft\Protect\Recovery
%SystemRoot%\System32\dhcp
%SystemRoot%\System32\wins
%SystemRoot%\System32\CertLog
%SystemRoot%\System32\LServer
%SystemRoot%\System32\spp\store
%SystemRoot%\System32\SleepStudy
%ProgramFiles%\Windows Defender Advanced Threat Protection\Classification\Configuration
%ProgramFiles%\Microsoft OneDrive\StandaloneUpdater\logs
%ProgramData%\Microsoft\Windows Defender\Scans
%ProgramData%\Microsoft\Windows Defender\Support
%ProgramData%\Microsoft\Windows Defender\Definition Updates
%ProgramData%\Microsoft\Search\Data
```

</details>

<details>
<summary>Default registry keys</summary>

Monitored:

```text
HKEY_LOCAL_MACHINE\SOFTWARE\WinFIMLog
HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows Defender
HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders
HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders
HKEY_LOCAL_MACHINE\System\CurrentControlSet\Control\Session Manager
HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\RunServicesOnce
HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\RunServices
HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run
HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\RunOnce
HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders
HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders
HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\Windows
HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run
HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Policies\System
HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\RunServicesOnce
HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\RunServices
HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL
HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Cryptography\Configuration\SSL\00010002
HKEY_CURRENT_USER\Software\Classes\Mscfile\Shell\Open\Command
HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\App Paths\Control.exe
HKEY_CURRENT_USER\Software\Classes\Exefile\Shell\Runas\Command
HKEY_LOCAL_MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Image File Execution Options
HKEY_LOCAL_MACHINE\System\CurrentControlSet\Enum\USBSTOR
HKEY_LOCAL_MACHINE\System\CurrentControlSet\Enum\USB
HKEY_CURRENT_USER\Environment
HKEY_CURRENT_USER\Control Panel\Desktop
HKEY_CURRENT_USER\Software\Microsoft\Command Processor
HKEY_CURRENT_USER\Software\Microsoft\Internet Explorer\Desktop\Components
HKEY_CURRENT_USER\Software\Microsoft\Internet Explorer\Explorer Bars
HKEY_CURRENT_USER\Software\Microsoft\Internet Explorer\Extensions
HKEY_CURRENT_USER\Software\Microsoft\Internet Explorer\UrlSearchHooks
HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\Terminal Server\Install\Software\Microsoft\Windows\CurrentVersion\Run
HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\Winlogon
HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Winlogon
HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\Run
HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\Control Panel\Desktop
HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\System\Scripts\Logoff
HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\System\Scripts\Logon
HKEY_CURRENT_USER\Software\Wow6432Node\Microsoft\Internet Explorer\Explorer Bars
HKEY_CURRENT_USER\Software\Wow6432Node\Microsoft\Internet Explorer\Extensions
HKEY_LOCAL_MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon
HKEY_LOCAL_MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Windows
HKEY_LOCAL_MACHINE\Software\Microsoft\Command Processor
HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Group Policy\Scripts\Shutdown
HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Group Policy\Scripts\Startup
HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run
HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System
HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Run
HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\RunOnce
HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\RunOnceEx
HKEY_LOCAL_MACHINE\Software\Microsoft\Active Setup\Installed Components
HKEY_LOCAL_MACHINE\Software\Policies\Microsoft\Windows\System\Scripts\Logoff
HKEY_LOCAL_MACHINE\Software\Policies\Microsoft\Windows\System\Scripts\Logon
HKEY_LOCAL_MACHINE\Software\Policies\Microsoft\Windows\System\Scripts\Shutdown
HKEY_LOCAL_MACHINE\Software\Policies\Microsoft\Windows\System\Scripts\Startup
HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Command Processor
HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Internet Explorer\Explorer Bars
HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Internet Explorer\Extensions
HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Internet Explorer\Toolbar
HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Windows\CurrentVersion\Run
HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Windows\CurrentVersion\RunOnce
HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Windows\CurrentVersion\RunOnceEx
HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Windows NT\CurrentVersion\Windows
HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Active Setup\Installed Components
HKEY_LOCAL_MACHINE\System\CurrentControlSet\Control\LSA
HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Keyboard Layout
HKEY_CURRENT_USER\Keyboard Layout\Preload
```

Excluded:

```text
HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Perflib
HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node\Microsoft\Windows NT\CurrentVersion\Perflib
```

</details>

## Event Logs

All events are in `Applications and Services Logs > DeltaZulu-WinFIMLog-Monitor > Operational` and have named fields. All times are in UTC. For a live finding, `OccurredAt` is the time of the change, normally accurate to milliseconds. For a baseline finding it is the time of the detection, because the change itself happened at an unknown time before. `OccurredAtSource` tells them apart: `KernelEvent` or `Notification` for live findings, `ChangeJournal` for files found in the [change journal](#change-journal), `Detection` for baseline findings.

If that channel cannot be written, WinFIMLog reports the problem in the `Application` log with the source `.NET Runtime`, at most once per minute. Findings are kept until the channel works again.

The log holds up to 1 GB, which is about 390,000 findings of the usual size. Then Windows overwrites the oldest events, whether a SIEM has read them or not. The largest events need 64 KB each, so far fewer of them fit. The file grows only as needed. To change the size, for example to 4 GB, run this after each installation or upgrade, because both set it to 1 GB:

```powershell
wevtutil sl DeltaZulu-WinFIMLog-Monitor/Operational /ms:4294967296
```

| Event ID | Description |
|----------|-------------|
| 7770 | Service error |
| 7771 | Service warning |
| 7776 | File / Directory creation |
| 7777 | File modification, rename or move |
| 7778 | File / Directory deletion |
| 7780 | Other service messages (start and stop, etc.) |
| 7786 | Registry key creation |
| 7787 | Registry key/value modification |
| 7788 | Registry key deletion |
| 7790 | Health heartbeat, every 60 seconds by default |
| 7791 | Coverage gap |
| 7792 | Monitoring source recovered |
| 7793 | Sink failure |
| 7794 | Monitoring scope changed |
| 7795 | Difference found by a baseline comparison |
| 7797 | Security audit attribution (optional) |
| 7798 | TPM baseline integrity unavailable |
| 7799 | System clock set, or time zone changed |

### Collecting the events

The provider name, channel name, event IDs, event versions and field names are stable. New fields are added at the end together with a higher event version. The wording of the messages can change, so rules must use the fields. All fields are listed in [`WinFIMLog.man`](src/WinFIMLog.EventProvider/WinFIMLog.man). A missing value is empty, control characters are written as `\uXXXX`, and a value above 4096 characters is cut and marked as truncated.

Example for the Wazuh agent:

```xml
<localfile>
  <location>DeltaZulu-WinFIMLog-Monitor/Operational</location>
  <log_format>eventchannel</log_format>
</localfile>
```

Wazuh lowercases the first letter of a field name and leaves out empty fields, so `TargetObject` becomes `win.eventdata.targetObject`. For Windows Event Forwarding, use the `RenderedText` format or register the provider on the collector too.

- Remove duplicates by `RecordId`, because an event can be written more than once.
- Compare registry paths without regard to case.
- Alert on every 7791, 7793 and 7798, and when 7790 is missing for more than twice the heartbeat interval.
- Alert on the source `.NET Runtime` in the `Application` log when the text starts with `WinFIMLog could not write to its Event Log channel`.

Event 7799 explains times that seem out of order. Its `Reason` is `ClockSet`, `ClockBehindRecordedEvents` if the clock was behind the recorded events when the service started, or `TimeZoneChanged`, which includes daylight saving time.

Findings, coverage gaps and health events wait in the database until they are written to the local channel, without a time limit, so a long failure uses disk space. The heartbeat shows their number and age. Service messages (7770, 7771 and 7780) are not kept and can be lost. WinFIMLog does not know whether a SIEM received an event.

## Limitations

- What changed while the service was stopped is found by the next snapshot, including deleted items. Files that were created and deleted in the meantime are found only with a [change journal](#change-journal). Other changes that were undone are missed.
- A snapshot is not a copy of a single moment. An item that keeps changing is stored as last seen, so the next snapshot usually reports it as changed.
- A file that another program holds exclusively has no hash.
- A new item in a registry key that cannot be read is not found until access is possible again. New files in a folder that cannot be listed are found only on NTFS volumes, and sometimes one snapshot later.
- A snapshot reports a renamed file as deleted and created, because items are identified by their path.
- Only the names of alternate data streams are recorded, not their content.
- `HKEY_CURRENT_USER` covers the users whose registry is loaded, normally those who are signed in. A change made while a user was away is found by the first snapshot after the next sign-in.
- The items of a user or drive that a snapshot sees for the first time are recorded but not reported as created.
- A change of the monitored or excluded paths starts the comparison of files again, and a change of the keys starts that of the registry again. This includes a new `Downloads` folder of a new user. What changed since the previous snapshot is then found only by live notifications.
- A key behind a registry link must be configured by its real path. Only the links that belong to Windows are translated.
- The process and user of a change are best effort. They can be missing, especially after the process has ended, and are not proof of who made it, because impersonation is not visible.
- A change that is made and undone between two snapshots is missed if its notification is lost. The [change journal](#change-journal) finds files that are gone, but not a file that was changed and restored. Known losses are reported as event 7791.
- A local administrator can write forged events, or change the service and its database.
- On a host with many monitored files, the first snapshot can take hours, because it gives way to other programs.

## Change journal

NTFS can record every change of a drive in a change journal. After lost notifications and after a start of the service, WinFIMLog reads there which monitored files were created, deleted, renamed or moved in the meantime and are gone. They are reported as events 7776 and 7778 with the time of the change, but without process. Hash, size and permissions are given only as previous values, if WinFIMLog knew the file and the local database is enabled. A file that was already reported live shortly before the loss can be reported again.

A drive of Windows Server can be without a journal. WinFIMLog does not create one and reports this once as event 7771. Check a drive with `fsutil usn queryjournal C:`. To create one with 256 MB:

```powershell
fsutil usn createjournal m=0x10000000 a=0x1000000 C:
```

The older part of a full journal is overwritten. If a gap is longer than the journal, WinFIMLog reports a coverage gap.

## Signed baselines

With the policy `Enable TPM-backed baseline integrity hardening`, or `TpmIntegrityMode` set to 1, WinFIMLog signs each completed baseline with a key that cannot leave the TPM. It checks the signature before it compares the next snapshot with that baseline. If the TPM cannot be used, the baseline is completed without a signature and event 7798 is written.

`WinFIMLog.exe uninstall` deletes the key. If that fails, the service stays installed. Test the policy, a second snapshot and the uninstallation on a test computer with the same kind of TPM before you use it in production.

This shows changes to a stored baseline. It does not protect against an administrator who controls the computer.

## Development

You need .NET 10, and the Windows SDK (`mc.exe` and `rc.exe`) for the event provider. `NtfsReader` is a Git submodule:

```powershell
# New clone
git clone --recurse-submodules https://github.com/zbalkan/WinFIMLog.git

# Existing clone, after pulling
git submodule sync --recursive
git submodule update --init --recursive
```

Restore, build, and test from the root of the repository:

```powershell
dotnet restore .\WinFIMLog.slnx
dotnet build .\WinFIMLog.slnx --configuration Release --no-restore
dotnet test .\WinFIMLog.slnx --configuration Release --no-build
```

The version is set in `Directory.Build.props`. The `Publish WinFIMLog release` workflow uses it for the tag and the win-x64 package.

## License

WinFIMLog is licensed under [AGPL-3.0](LICENSE.txt). The `NtfsReader` component is licensed separately under [LGPL-2.1](src/NtfsReader/LICENSE).

## Special thanks to:

### Icons8

[Film Noir](https://icons8.com/icon/6883/film-noir) icon by [Icons8](https://icons8.com) is used for the executable.

### Mariano S. Cosentino

Thanks to Mariano S. Cosentino's [REG_2_ADMX script](https://mscosentino-en.blogspot.com/2010/02/convert-registry-file-to-admx-policy.html), the initial draft of the ADMX files are created.

### redblueteam

The event IDs are taken from [WINFIM.NET](https://github.com/redblueteam/WinFIM.NET). Thanks [redblueteam](https://github.com/redblueteam) for inspiration.
