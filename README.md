# WinFIMLog

[![DevSkim](https://github.com/zbalkan/WinFIMLog/actions/workflows/devskim.yml/badge.svg)](https://github.com/zbalkan/WinFIMLog/actions/workflows/devskim.yml) [![Publish.yml](https://github.com/zbalkan/WinFIMLog/actions/workflows/publish.yml/badge.svg)](https://github.com/zbalkan/WinFIMLog/actions/workflows/publish.yml)

## Overview

WinFIMLog is a Windows service for monitoring critical directories and Registry keys.

## Usage

1. Publish the service and install it with `WinFIMLog.exe install`.
2. Default preferences are written to `HKLM\SOFTWARE\WinFIMLog`; machine policy at
   `HKLM\SOFTWARE\Policies\WinFIMLog` takes precedence value by value.
3. The filesystem monitoring will always be started.
4. Filesystem and registry snapshots run at startup and recur at their
   independently configured intervals.
5. Use the policy template in the [`ADMX`](ADMX) folder for domain installations
   to manage the configuration. Copy `WinFIMLog.admx` and the `en-US` folder to
   `PolicyDefinitions`.
6. WinFIMLog evidence supports, but does not replace, incident investigation.
   Correlate it with sources such as Sysmon events 2, 9, 11, 12, 13, 14, 15,
   23 and 26.

## Internals

WinFIMLog supplies a hard-coded default scope when no effective preference or
policy value exists.

Filesystem snapshots include files, directories, reparse points, permissions and
the names of alternate data streams; the targets of reparse points are not
followed. Registry snapshots include the configured keys and their typed values.
Persistent differences from the previous snapshot are reported as event 7795.

Live notifications report changes faster than snapshots but do not prove
completeness. A change that is made and undone between two snapshots can be
missed. The process and user of a change are best effort and can be missing,
especially after the process has ended. When WinFIMLog detects that notifications
were lost, it reports a coverage gap as event 7791. The next snapshot finds the
changes that are still present.

The repository is AGPL-3.0 licensed and consumes the separately licensed
LGPL-2.1 `NtfsReader` component as a Git submodule; its licence is retained in
[`src/NtfsReader/LICENSE`](src/NtfsReader/LICENSE).

For ease of use, an ADMX file is created. So, the monitored paths, excluded paths (such as log folders), and excluded file extensions (such as log, evtx, etl) can be set via Group Policy. Suggested values for Group Policies can be found below.

## Suggested values

<table style="border-collapse: collapse; width: 100%; height: 144px;" border="1">
    <tbody>
        <tr style="height: 18px;">
            <td style="width: 23.1657%; height: 18px;"><h3>Registry Value</h3></td>
            <td style="width: 76.8343%; height: 18px;"><h3>Registry ValueData</h3></td>
        </tr>
        <tr style="height: 18px;">
            <td style="width: 23.1657%; height: 18px;">Monitored Paths</td>
            <td style="width: 76.8343%; height: 18px;">
                <ul>
                    <li>%SystemRoot%\System32</li>
                    <li>%SystemRoot%\SysWOW64</li>
                    <li>%ProgramFiles%</li>
                    <li>%ProgramFiles(x86)%</li>
                    <li>%PROGRAMDATA%\Microsoft\Windows\Start Menu\Programs\Startup</li>
                    <li>%SYSTEMDRIVE%\Users\*\Downloads</li>
                    <li>%SYSTEMDRIVE%\Users\*\Documents\PowerShell</li>
                    <li>%SYSTEMDRIVE%\Users\*\Documents\WindowsPowerShell</li>
                </ul>
            </td>
        </tr>
        <tr style="height: 18px;">
            <td style="width: 23.1657%; height: 18px;">Excluded Paths</td>
            <td style="width: 76.8343%; height: 18px;">
                <ul>
                    <li>%SystemRoot%\System32\winevt</li>
                    <li>%SystemRoot%\System32\sru</li>
                    <li>%SystemRoot%\System32\config</li>
                    <li>%SystemRoot%\System32\catroot2</li>
                    <li>%SystemRoot%\System32\LogFiles</li>
                    <li>%SystemRoot%\System32\wbem</li>
                    <li>%SystemRoot%\System32\WDI\LogFiles</li>
                    <li>%SystemRoot%\System32\Microsoft\Protect\Recovery</li>
                    <li>%SystemRoot%\SysWOW64\winevt</li>
                    <li>%SystemRoot%\SysWOW64\sru</li>
                    <li>%SystemRoot%\SysWOW64\config</li>
                    <li>%SystemRoot%\SysWOW64\catroot2</li>
                    <li>%SystemRoot%\SysWOW64\LogFiles</li>
                    <li>%SystemRoot%\SysWOW64\wbem</li>
                    <li>%SystemRoot%\SysWOW64\WDI\LogFiles</li>
                    <li>%SystemRoot%\SysWOW64\Microsoft\Protect\Recovery</li>
                    <li>%ProgramFiles%\Windows Defender Advanced Threat Protection\Classification\Configuration</li>
                    <li>%ProgramFiles%\Microsoft OneDrive\StandaloneUpdater\logs</li>
                </ul>
            </td>
        </tr>
        <tr style="height: 18px;">
            <td style="width: 23.1657%; height: 18px;">Excluded Extensions</td>
            <td style="width: 76.8343%; height: 18px;">
                <ul>
                    <li>.log</li>
                    <li>.evtx</li>
                    <li>.etl</li>
                    <li>.wal</li>
                    <li>.db-wal</li>
                    <li>.db</li>
                </ul>
            </td>
        </tr>
        <tr style="height: 18px;">
            <td style="width: 23.1657%; height: 18px;">Enable Registry Monitoring</td>
            <td style="width: 76.8343%; height: 18px;">
                <p>1 (true)</p>
            </td>
        </tr>
        <tr style="height: 18px;">
            <td style="width: 23.1657%; height: 18px;">Monitored Keys</td>
            <td style="width: 76.8343%; height: 18px;">
                <ul>
                    <li>HKEY_LOCAL_MACHINE\SOFTWARE\WinFIMLog</li>
                    <li>HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Microsoft Defender</li>
                    <li>HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders</li>
                    <li>HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders</li>
                    <li>HKEY_LOCAL_MACHINE\System\CurrentControlSet\Control\Session Manager</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\RunServicesOnce</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\RunServices</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\RunOnce</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\Windows</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\RunServicesOnce</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\RunServices</li>
                    <li>HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL</li>
                    <li>HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Lsa\FipsAlgorithmPolicy</li>
                    <li>HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Cryptography\Configuration\SSL\00010002</li>
                    <li>HKEY_CURRENT_USER\Software\Classes\Mscfile\Shell\Open\Command</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\App Paths\Control.exe</li>
                    <li>HKEY_CURRENT_USER\Software\Classes\Exefile\Shell\Runas\Command\IsolatedCommand</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Microsoft\Windows Nt\CurrentVersion\Imagefileexecutionoptions</li>
                    <li>HKEY_LOCAL_MACHINE\System\CurrentControlSet\Enum\USBTor</li>
                    <li>HKEY_LOCAL_MACHINE\System\CurrentControlSet\Enum\USB</li>
                    <li>HKEY_CURRENT_USER\Environment</li>
                    <li>HKEY_CURRENT_USER\Control Panel\Desktop\Scrnsave.exe</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Command Processor\Autorun</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Internet Explorer\Desktop\Components</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Internet Explorer\Explorer Bars</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Internet Explorer\Extensions</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Internet Explorer\UrlSearchHooks\Server\Install\Software\Microsoft\Windows\CurrentVersion\Run</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\Windows\Run</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Winlogon</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\Shell</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\Run</li>
                    <li>HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\Control Panel\Desktop\Scrnsave.exe</li>
                    <li>HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\System\Scripts\Logoff</li>
                    <li>HKEY_CURRENT_USER\Software\Wow6432Node\Microsoft\Internet Explorer\Explorer Bars</li>
                    <li>HKEY_CURRENT_USER\Software\Wow6432Node\Microsoft\Internet Explorer\Extensions</li>
                    <li>HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Winlogon</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\Notify</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\Shell</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\System</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\Taskman</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\GroupPolicy\Scripts\Shutdown</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\GroupPolicy\Scripts\Startup</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\Shell</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Run</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\RunOnce</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Policies\Microsoft\Windows\System\Scripts\Logoff</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Policies\Microsoft\Windows\System\Scripts\Logon</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Policies\Microsoft\Windows\System\Scripts\Shutdown</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Policies\Microsoft\Windows\System\Scripts\Startup</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Command\Processor\Autorun</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Internet Explorer\Explorer Bars</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Internet Explorer\Extensions</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Internet Explorer\Toolbar</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Windows\CurrentVersion\Run</li>
                    <li>HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Windows\CurrentVersion\RunOnce</li>
                    <li>HKEY_LOCAL_MACHINE\System\CurrentControlSet\Control\LSA</li>
                    <li>HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Keyboard Layout</li>
                    <li>HKEY_CURRENT_USER\Keyboard Layout\Preload</li>
                </ul>
            </td>
        </tr>
        <tr style="height: 18px;">
            <td style="width: 23.1657%; height: 18px;">Excluded keys</td>
            <td style="width: 76.8343%; height: 18px;"></td>
        </tr>
        <tr style="height: 18px;">
            <td style="width: 23.1657%; height: 18px;">Heartbeat interval</td>
            <td style="width: 76.8343%; height: 18px;">60</td>
        </tr>
    </tbody>
</table>

## Event Logs

All events are in `Applications and Services Logs > DeltaZulu-WinFIMLog-Monitor > Operational` and have named fields. All times are in UTC. For a live finding, `OccurredAt` is the time of the change, normally accurate to milliseconds. For a baseline finding it is the time of the detection, because the change itself happened at an unknown time before. `OccurredAtSource` tells them apart: `KernelEvent` or `Notification` for live findings, `Detection` for baseline findings.

If that channel cannot be written, WinFIMLog reports the problem in the `Application` log with the source `.NET Runtime`, at most once per minute. Findings stay in the outbox until the channel works again.

Event logs IDs are taken from [WINFIM.NET](https://github.com/redblueteam/WinFIM.NET). Thanks [redblueteam](https://github.com/redblueteam) for inspiration.

| Event ID | Description |
|----------|-------------|
| 7770 | Service error |
| 7771 | Service warning |
| 7776 | File / Directory creation |
| 7777 | File modification, rename or move |
| 7778 | File / Directory deletion |
| 7786 | Registry key creation |
| 7787 | Registry key/value modification |
| 7788 | Registry key deletion |
| 7780 | Other service messages (start and stop, etc.) |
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

- What changed while the service was stopped is found by the next snapshot, including deleted items. Only changes that were undone in the meantime are missed.
- A snapshot is not a copy of a single moment. An item that keeps changing is stored as last seen, so the next snapshot usually reports it as changed.
- A file that another program holds exclusively has no hash.
- A new item in a registry key that cannot be read is not found until access is possible again. New files in a folder that cannot be listed are found only on NTFS volumes, and sometimes one snapshot later.
- A snapshot reports a renamed file as deleted and created, because items are identified by their path.
- Only the names of alternate data streams are recorded, not their content.
- `HKEY_CURRENT_USER` covers the users whose registry is loaded, normally those who are signed in.
- A key behind a registry link must be configured by its real path. Only the links that belong to Windows are translated.
- The process and user of a change are not proof of who made it. Impersonation is not visible.
- A local administrator can write forged events, or change the service and its database.
- On a host with many monitored files, the first snapshot can take hours, because it gives way to other programs.

## Signed baselines

With the policy `Enable TPM-backed baseline integrity hardening`, or `TpmIntegrityMode` set to 1, WinFIMLog signs each completed baseline with a key that cannot leave the TPM. It checks the signature before it compares the next snapshot with that baseline. If the TPM cannot be used, the baseline is completed without a signature and event 7798 is written.

`WinFIMLog.exe uninstall` deletes the key. If that fails, the service stays installed. Test the policy, a second snapshot and the uninstallation on a test computer with the same kind of TPM before you use it in production.

This shows changes to a stored baseline. It does not protect against an administrator who controls the computer.

## Installation

### Self-installing service executable

WinFIMLog now follows a Sysmon-like self-installer pattern: publish the service, copy or run the published `WinFIMLog.exe` on the target host, and let the executable create or remove its own Windows Service registration. This avoids the old WiX/MSI project and keeps deployment to a single published application folder.

Publish the self-contained Windows build first:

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

Run the self-installer from an elevated PowerShell prompt to stop and delete the service:

```powershell
.\publish\win-x64\WinFIMLog.exe uninstall
```

The recorded events remain in `%SystemRoot%\System32\winevt\Logs\DeltaZulu-WinFIMLog-Monitor%4Operational.evtx`, and a new installation continues the same log. Add `--remove-events` to delete them as well.

Add `--remove-files` to remove the installed application directory as well. If another program, such as Event Viewer, still uses one of the files, Windows deletes the rest at the next restart.

```powershell
.\publish\win-x64\WinFIMLog.exe uninstall --remove-files --remove-events
```

## Development

You need .NET 10 for the service. Version metadata is centralized in `Directory.Build.props`, and the `Publish WinFIMLog release` GitHub Actions workflow reads that version to tag and package a win-x64 release asset. Building the event provider needs the Windows SDK (`mc.exe` and `rc.exe`). The installer is built into the service executable and does not require WiX Toolset or the legacy .NET Framework feature set.

`NtfsReader` is tracked as a Git submodule. Clone WinFIMLog with the submodule populated, or initialize it before restoring, building, or testing. The parent repository records the NtfsReader commit used by each WinFIMLog revision; the commands below therefore check out that pinned revision rather than an arbitrary current NtfsReader branch tip. See the [Git documentation on submodules](https://git-scm.com/docs/git-submodule).

```powershell
# New clone
git clone --recurse-submodules https://github.com/zbalkan/WinFIMLog.git

# Existing clone, after pulling a revision that introduces or changes a submodule
git submodule update --init --recursive
```

When `.gitmodules` changes a submodule URL, synchronize the local configuration before initialization:

```powershell
git submodule sync --recursive
git submodule update --init --recursive
```

Restore, build, and test the repository through the solution from its root:

```powershell
dotnet restore .\WinFIMLog.slnx
dotnet build .\WinFIMLog.slnx --configuration Release --no-restore
dotnet test .\WinFIMLog.slnx --configuration Release --no-build
```

## Special thanks to:

### Icons8

[Film Noir](https://icons8.com/icon/6883/film-noir) icon by [Icons8](https://icons8.com) is used for the executable.

### Mariano S. Cosentino

Thanks to Mariano S. Cosentino's [REG_2_ADMX script](https://mscosentino-en.blogspot.com/2010/02/convert-registry-file-to-admx-policy.html), the initial draft of the ADMX files are created.
