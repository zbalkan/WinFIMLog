# ADR-0014 — Explicit product limitations

* Status: Accepted
* Date: 2026-08-16

## Decision

WinFIMLog is snapshot-first. Recurring snapshots provide eventual detection of
persistent state differences; notification sources provide lower latency and
best-effort attribution. The following limitations remain explicit.

## Completeness and evidence

* Activity which creates and deletes an object entirely between snapshots may
  be absent if the notification source also misses it. WinFIMLog does not own a
  replayable audit history.
* Service downtime and boot activity have no live notification coverage.
  Persistent filesystem or registry state left by that activity is detected by
  the next complete snapshot; transient activity is not guaranteed.
* A failed or interrupted snapshot is retained as `Building` or `Invalid` and
  is never completeness evidence. Detection is delayed until a later successful
  snapshot.
* Cursorless filesystem capture is not a transactional point-in-time volume image. Two
  observations agree for every item except those that keep changing. These are stored as last
  seen, so the next baseline usually reports them as changed.
* A new item in a registry key that cannot be read is not found until access is possible again. The
  same is true for a new file in a folder that cannot be listed, unless the NTFS file table of the volume can be read. A file
  that was created there just before a baseline can be missing until the next one, because the NTFS
  file table is read from the disk. Items known from the previous baseline are checked by
  their path, so they are reported as deleted only if they are gone. A known registry value in such
  a key is reported as changed, because its content is no longer available.
* Windows can send attribute and size notifications when an unchanged system file is first opened.
  WinFIMLog leaves them out if the NTFS change time shows that the file did not change recently.
  A program that sets this time back through a low-level call can hide an attribute change from
  live monitoring. The next baseline still finds a file that became hidden or read-only, if an
  earlier baseline of schema version 2 exists. Content, permission, rename and delete events do not
  depend on the change time.
* The filesystem scan asks Windows for background mode, so that it gives way to other programs. It
  then takes longer. If Windows refuses, the scan runs at normal priority. On a host with many monitored files, the first baseline can take hours.
* Path is the current entity identity. Rename and delete/recreate continuity is
  therefore not authoritative; snapshot comparison reports path creation and
  deletion, while live rename evidence may carry old/new paths.
* Named ADS are enumerated, but only the unnamed `$DATA` stream is hashed.
  Reparse points are recorded as nodes and deliberately not traversed.

## Notification sources

* `FileSystemWatcher` can overflow. WinFIMLog reports the affected scope,
  recreates the watcher and requests reconciliation, but operations within the
  gap are not a replayable history.
* Registry ETW can lose events under load. Runtime loss counters produce a gap
  event and a registry snapshot request; attribution for the lost operations is
  unrecoverable.
* HKCU means every currently loaded SID hive. Offline profiles are not mounted;
  the concrete loaded-hive manifest is recorded in baseline lineage so logon and
  logoff do not masquerade as Registry deletion or creation.
* Windows reports registry changes under the real path of a key. WinFIMLog translates the links that
  belong to Windows: the current control set, the classes of each user, and the hive of the system
  account. A key below any other registry link must be configured by its real path.
* Admission uses a bounded in-memory queue. Queue-full shedding and forced
  process termination are explicit gaps bounded, for persistent changes, by the
  next complete snapshot.

## Attribution

* Filesystem attribution is best-effort path/time correlation and can select a
  concurrent operation or remain unattributed.
* Registry attribution uses the process starts and ends of its own kernel session.
  After lost kernel events, the confidence is low for processes that were already
  known. The image path is missing when a process ended before its start was read, or
  when Windows denies access to it.
* Ordinary kernel process attribution is not impersonation-safe and must not be
  interpreted as an authoritative token subject.

## Delivery and retention

* A local administrator can write forged events to the WinFIMLog channel, because Windows does not
  enforce the channel permission against administrators. Ordinary users cannot.
* Local Event Log hand-off is the current delivery boundary. Downstream SIEM
  receipt is not acknowledged by WinFIMLog.
* Accepted live observations and their stable envelopes share a durable outbox
  transaction. Event Log retry is at-least-once, so consumers deduplicate by
  `RecordId`. A process kill can still lose notifications not yet admitted.
* Delivered outbox envelopes and complete baseline generations use bounded,
  configurable retention. Pending outbox evidence is never time-expired. A
  prolonged sink outage can therefore consume local disk; pending count and age
  are health signals and operators must alert before capacity is exhausted.
