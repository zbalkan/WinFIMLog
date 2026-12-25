# ADR-0009 — Attribution evidence boundary

* Status: Accepted
* Date: 2026-08-16

## Decision

Attribution is optional evidence attached to an observation. It is never a correctness dependency: disabling either attribution tier does not disable filesystem or registry snapshots, alter a baseline, or suppress a finding.

## Evidence vocabulary

| Evidence | Meaning |
|---|---|
| Process identity | A kernel process instance identified by PID **and** the time of the event; PID alone is not an identity. |
| Token subject | The native subject SID/name in a Security audit record. This can describe an impersonating subject where process-level ETW cannot. |
| Process user | The SID that the kernel recorded when the process started. It names the account of the process, not of an impersonating thread. |
| Inferred user | A user obtained by opening a process token after an event. It is a best-effort inference, not the event's native subject. |
| Unavailable evidence | The source supplied a reference, but rundown, process lifetime, access rights, audit policy, or channel access prevented collection. |

Every live filesystem and registry finding carries `AttributionStatus`, `AttributionMethod`, `AttributionConfidence`, `AttributionSourceTimestamp` and `AttributionMissingReason`. `Attributed` means the event joined a reuse-safe process instance. `Unattributed` means no event correlated. `Unavailable` means referenced evidence could not be retrieved. `RundownMissing` means the mandatory start-of-session process capture did not supply an instance. `ImpersonationAmbiguous` means process identity is known but is insufficient to claim the acting token subject. Findings remain present in every state.

## Kernel ETW tier

The existing kernel session enables process start/stop, process rundown, FileIO, and FileIOInit events. The rundown lists the processes that already run when the session starts. Windows kernel events carry no unique process number, so file activity joins the process that had the PID at the time of the file event. Process and file events come from one session with one clock, so a reused PID cannot select a different process. A process that has ended stays available for its earlier file events until another process gets the same PID.

Registry monitoring follows the processes in its own kernel session in the same way. A registry event names its process itself, so the confidence of an attributed event is `High`. After lost kernel events, WinFIMLog may have missed that a known process ended and that its PID was reused. Such an attribution has the confidence `Low` and the reason `KernelEventsLost`, until the process with that PID is seen starting.

The source timestamp is the time that the kernel recorded, in UTC. If that time cannot be right, it is the time of arrival, as described in [Time](0020-time.md). It is empty when no event was found. The join between a file notification and a kernel event uses the path, the kind of change and the time, which may differ by up to ten seconds. A change that has been reported does not explain a later one. Confidence is `High` only when exactly one process, not counting `System`, did what the finding says, and `None` for missing evidence. `Low` names the most likely process, and `AttributionMissingReason` says why it is not certain:

| Reason | Meaning |
|---|---|
| `SeveralProcesses: name (PID), …` | These processes changed the file so quickly that their findings cannot be told apart. The list ends with `...` when there were too many to remember |
| `KernelEventsLost` | Kernel events were lost, so the PID may belong to another process |
| `NoMatchingFileEvent` | The process opened the file or changed it before, but no event shows it doing this |
| `WrittenBySystem` | Windows wrote the file for another program, or for a client on another host |

Events are kept for at least ten minutes. When a queue of notifications takes longer, findings can lose their attribution.

The user comes from the kernel event of the process start, so it stays available after the process has ended. If that event names no user, the token of the running process is read instead, and the user is empty if the process has already ended. The image path is always read from the running process and is empty after exit or access denial.

Ordinary kernel process attribution is **not impersonation-safe**. It identifies the process, not necessarily the effective token on the thread which performed an operation. Consumers must not reinterpret a process account as a native subject.

The filesystem attribution tier owns one machine-wide ETW session named `WinFIMLog-FileIO`. The stable name lets startup replace a session left behind by an unclean service exit instead of consuming another kernel logger. On upgrade, startup also removes orphaned sessions created by older releases under the `WinFIMLog-FileIO-<pid>` naming scheme. Administrator rights are still required to enable the kernel provider.

## Optional SACL/Security tier

SACL attribution is disabled by default. Configure a small list of literal `Attribution:Sacl:FileScopes` and/or `RegistryScopes`; wildcards are rejected and the combined list is capped at 64. Deployment owners, rather than WinFIMLog, own applying and restoring SACLs. Broad auditing is expressly unsupported.

At startup the tier calls `AuditQuerySystemPolicy` for the **File System** and **Registry** audit subcategories, then verifies access to the Security channel. A missing policy or access dependency emits a coverage-gap health event and fails service startup visibly. The consumer selects events 4663 and 4657 and emits structured Diagnostic event 7797 containing the native subject, object name, prior/new value fields where Windows supplies them, and the complete native XML evidence.

Enabling object-access auditing can materially increase Security-log and forwarding volume. Operators must measure the declared scope, size retention for peak load, restrict Security-log readers, and ensure collection before overwrite. Uninstall or scope removal must restore SACLs and audit policy through the organisation's configuration owner; WinFIMLog deliberately does not mutate either dependency.

Release operators run `scripts/phase6-attribution-check.ps1` after service installation, adding `-SaclTier` when that tier is enabled. This repeatable check verifies the service/provider and makes missing audit policy or Security-channel access a failing release-gate result.

## Explicit non-goal: NTFS `LastUser`

Proposed NTFS `LastUser` attribution is closed as invalid. Application-written document metadata is attacker-controlled and is not identity evidence. It must never populate attribution fields.
