# ADR-0012 — Structured event contract

* Status: Accepted
* Date: 2026-08-16, revised 2026-12-24

## Decision

Events are defined in [`WinFIMLog.man`](../../src/WinFIMLog.EventProvider/WinFIMLog.man). The
provider name, channel name, event IDs, event versions and field names are the public contract. The
readable message is not: its wording may change in any release, so rules must use the fields.

| Item | Value |
|---|---|
| Provider | `DeltaZulu-WinFIMLog-Monitor` |
| Provider GUID | `{6B0C1F3E-6C0F-4F0B-9D0B-6D7E0B6B7A51}` |
| Channel | `DeltaZulu-WinFIMLog-Monitor/Operational` |
| Event version | `2` |

A new field is added at the end of a template together with a higher event version. Existing fields
will not change name, position or meaning.

### Event IDs

| ID | Level | Meaning |
|---:|---|---|
| 7770 | Error | Service or monitoring error |
| 7771 | Warning | Service or monitoring warning |
| 7776 | Information | Filesystem object created |
| 7777 | Information | Filesystem object changed, renamed or moved |
| 7778 | Information | Filesystem object deleted |
| 7780 | Information | Other service message, including lifecycle |
| 7786 | Information | Registry key or value created |
| 7787 | Information | Registry key or value changed |
| 7788 | Information | Registry key or value deleted |
| 7790 | Information | Health heartbeat and queue counters |
| 7791 | Error | Scoped coverage gap |
| 7792 | Information | Monitoring source recovered |
| 7793 | Error | Database or Event Log sink failure |
| 7794 | Warning | Effective configuration changed |
| 7795 | Warning | Tier 0 baseline reconciliation finding |
| 7796 | — | Retired aggregation summary; not reused |
| 7797 | Information | Optional native Security-audit attribution evidence |
| 7798 | Error | TPM baseline integrity unavailable |
| 7799 | Warning | Clock set, clock behind the recorded events at the start, or time zone changed |

### Fields

Every event starts with `OccurredAt` (UTC, see [Time](0020-time.md)) and `RecordId` (stable identifier for deduplication).
All except service messages continue with `ScopeHash`, the identity of the effective scope.

| ID | Record type | Further fields |
|---|---|---|
| 7776, 7777, 7778 | FileSystemFinding | `Operation`, `TargetFilename`, `PreviousFilename`, `ObjectType`, `CurrentHash`, `PreviousHash`, `CurrentSizeBytes`, `PreviousSizeBytes`, `CurrentAcl`, `PreviousAcl`, `RenameCorrelationMethod`, `RenameCorrelationConfidence`, `AttributionStatus`, `AttributionMethod`, `AttributionConfidence`, `AttributionSourceTimestamp`, `AttributionMissingReason`, `ProcessId`, `ProcessName`, `Image`, `UserSid`, `User`, `OccurredAtSource` |
| 7786, 7787, 7788 | RegistryFinding | `Operation`, `TargetObject`, `Hive`, `ValueName`, `Details`, `EvidenceStatus`, `EvidenceMissingReason`, `CurrentAcl`, `PreviousAcl`, `AttributionStatus`, `AttributionMethod`, `AttributionConfidence`, `AttributionSourceTimestamp`, `AttributionMissingReason`, `ProcessId`, `ProcessName`, `Image`, `UserSid`, `User`, `OccurredAtSource` |
| 7795 | BaselineFinding | `BaselineId`, `Source`, `Operation`, `Identity`, `PreviousPath`, `CurrentPath`, `DetectedAt`, `OccurredAtSource` |
| 7790 | Health | `QueueDepth`, `OldestItemAgeMs`, `Accepted`, `Processed`, `Dropped`, `EnrichmentFailures`, `FileSystemSnapshotRunning`, `FileSystemSnapshotFailures`, `FileSystemSnapshotLastSuccess`, `FileSystemSnapshotLastDurationMs`, `RegistrySnapshotRunning`, `RegistrySnapshotFailures`, `RegistrySnapshotLastSuccess`, `RegistrySnapshotLastDurationMs`, `EventOutboxPending`, `EventOutboxOldestAgeMs`, `DatabaseBytes`, `DatabaseVolumeFreeBytes` |
| 7791 | CoverageGap | `Source`, `Scope`, `Reason`, `LostCount` |
| 7792 | SourceRecovered | `Source`, `Scope`, `Action` |
| 7793 | SinkFailure | `Sink`, `Reason`, `Attempt` |
| 7794 | ConfigurationChanged | `PreviousScopeHash`, `CurrentScopeHash` |
| 7797 | SecurityAuditAttribution | `NativeEventId`, `NativeProvider`, `SubjectUserSid`, `SubjectUserName`, `ObjectName`, `OldValue`, `NewValue`, `NativeEvidence` |
| 7798 | TpmIntegrityUnavailable | `Scope`, `Reason`, `FallbackAlgorithm` |
| 7799 | ClockChanged | `Reason`, `PreviousTime`, `CurrentTime`, `DifferenceMs`, `PreviousTimeZone`, `CurrentTimeZone`, `PreviousUtcOffsetMinutes`, `CurrentUtcOffsetMinutes` |
| 7770, 7771, 7780 | ServiceMessage | `Component`, `Message`, `Exception` |

All values are text. A missing value is empty. Control characters are written as `\uXXXX`, so
monitored data cannot forge lines or shift fields. A value above 4096 characters is cut and ends
with `... [truncated, original length N]`; the outbox keeps the complete value until its retention
expires.

When a registry finding reports a written value, `Details` is the data that the call wrote, with
variables such as `%TEMP%` left as they are. Windows delivers up to 2048 bytes of it with the event.
Anything missing is read from the registry afterwards and can already be newer. `EvidenceStatus` is
then `Partial`, and `EvidenceMissingReason` gives one of these reasons. Other reasons concern other
evidence, such as the ACL.

| Reason | Meaning |
|---|---|
| `ValueDataEndReadLater` | The beginning is as written; the rest was read afterwards |
| `ValueDataEndUnknown` | Only the beginning is shown, because the value had already changed |
| `ValueDataReadLater` | Windows delivered no data, so all of it was read afterwards |

### Names

Names are PascalCase. A Sysmon name is used only where the value has the same meaning:
`TargetFilename`, `TargetObject`, `Details`, `Image`, `ProcessId` and `User`. Registry paths
use the short root names, as Sysmon does: `HKLM`, `HKU`, `HKCU`, `HKCR` and `HKCC`. Security audit evidence
keeps the names of the Windows Security event. A unit is a suffix, as in `CurrentSizeBytes` and
`OldestItemAgeMs`, and the two sides of a change are `Previous…` and `Current…`.

`Image` is the full path of the executable. It is empty when the process has exited or Windows does
not disclose the path; `ProcessName` is usually still available then. Attribution fields are optional
evidence and do not affect whether a finding is emitted. Their meanings and trust boundaries are
defined in [Attribution](0009-attribution-evidence-boundary.md).

### Operations

`Operation` is `Created`, `Modified`, or `Deleted`. A same-volume rename or move
reported by `FileSystemWatcher` is `RenamedOrMoved` and carries `PreviousFilename` and the new
`TargetFilename` under event 7777. Windows exposes a copied destination only as a creation,
so a copy is truthfully emitted as event 7776/`Created`; no unsupported source-path
claim is inferred. Moves that cross watcher or volume boundaries can likewise appear
as a deletion plus a creation. ACL-only notifications are findings when the captured
ACL differs and carry both current and previously projected ACL evidence when the
local projection is enabled.

A registry call is a finding only when it changed the registry. Opening an existing key uses the same
Windows call as creating one, and Windows can refuse a creation or a deletion. Programs can also tag
their own open handle. None of these is a finding. If Windows does not say what a call did, the event
is kept.

`ReadDirectoryChangesW`-style notifications are namespace notifications, not a
signal that the application which made the change has closed its handle. The live
pipeline therefore uses a bounded 75 ms normalization window to fold redundant
`Changed` notifications into a preceding create or rename, then performs enrichment.
It never waits for handle closure, which can be delayed indefinitely. Content reads
open with `FileShare.ReadWrite | FileShare.Delete`, allowing them to coexist with the
DELETE access used by Windows rename operations. A genuinely incompatible sharing
mode can still make hash evidence temporarily unavailable; the finding is retained
with empty evidence rather than delaying or dropping the namespace observation.

The basic watcher removal notification contains only a path. When local projection
is enabled, deletion event 7778 recovers the last observed object type, logical size,
hash, and ACL from that projection; without it, unavailable evidence remains null or
empty rather than being guessed. An add/change for an object that vanishes before
enrichment is still emitted with `Unknown`/unavailable evidence, preserving the
namespace observation despite the unavoidable basic-watcher metadata race.
`ReadDirectoryChangesExW` extended removal metadata and file IDs are not currently
available through the managed `System.IO.FileSystemWatcher` source. On Windows, that
type [calls `ReadDirectoryChangesW`](https://github.com/dotnet/dotnet/blob/c76d92abc5c643acc63895c14640bdc1eb515ef1/src/runtime/src/libraries/System.IO.FileSystem.Watcher/src/System/IO/FileSystemWatcher.Windows.cs#L142-L151)
and [assumes adjacent old/new records in one returned buffer](https://github.com/dotnet/dotnet/blob/c76d92abc5c643acc63895c14640bdc1eb515ef1/src/runtime/src/libraries/System.IO.FileSystem.Watcher/src/System/IO/FileSystemWatcher.Windows.cs#L247-L304)
when it constructs `RenamedEventArgs`. Consequently, a complete pair is explicitly
reported as `RuntimeAdjacentBufferPair` with `Low` confidence, not as file-ID-confirmed
identity. If the runtime surfaces only the old half, WinFIMLog records a deletion; if
it surfaces only the new half, WinFIMLog records a creation. It never invents the
missing path. The similarly named Roslyn language-server type is only an LSP protocol
data contract and is not the filesystem notification implementation.

The [VS Code Windows watcher](https://github.com/microsoft/vscode-filewatcher-windows/blob/main/FileWatcher/FileWatcher.cs#L64-L85)
likewise wraps `System.IO.FileSystemWatcher` and maps a rename to creation and deletion
according to which paths are inside its watched root.
WinFIMLog follows that boundary rule: a move out of effective scope is a deletion, a
move into scope is a creation, and paths outside effective scope are not included in
the event. It retains a qualified rename only when both paths are monitored.

FileWatcherEx adds a [50 ms *quiet-period* processor](https://github.com/d2phap/FileWatcherEx/blob/main/Source/D2Phap.FileWatcherEx/Helpers/EventProcessor.cs#L8-L71)
and [final-state-oriented normalization rules](https://github.com/d2phap/FileWatcherEx/blob/main/Source/D2Phap.FileWatcherEx/Helpers/EventNormalizer.cs#L14-L79)
such as suppressing create-then-delete and merging rename chains. Those rules are
appropriate for UI cache invalidation but not for integrity evidence: WinFIMLog keeps
create/delete and each namespace transition. Its 75 ms window is a fixed upper bound,
not a quiet period that can be extended indefinitely by a busy directory, and only
folds redundant `Changed` noise into the associated observation.

The watcher cannot identify a read as a copy-out operation because reads need not
change directory-listing metadata. It also cannot prove that a newly created file is
a copy merely because its hash matches another file. WinFIMLog therefore reports only
the observable destination creation and makes no copy-source or copy-out claim.

With path identity, a rename in baseline finding 7795 is represented by deterministic
deleted and created results rather than an unsupported claim of stable rename continuity.

## Release-gate smoke check

Run [`scripts/phase1-smoke-test.ps1`](../../scripts/phase1-smoke-test.ps1) from an elevated PowerShell prompt on the minimum supported Windows host after installing and starting the service. The script creates, changes, copies, renames, changes the ACL of, and removes files, then creates, modifies, and removes Registry data under the current user's Run key. It fails unless IDs 7776, 7777, 7778, 7786, 7787, and 7788 are observed with the expected complex-operation evidence. The minimum-host workflow runs this operational release gate and retains the exported channel.
