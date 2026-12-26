# ADR-0011 — Baseline and evidence data model

* Status: Accepted
* Date: 2026-08-16

## Decision

## Identity decision (D4)

Filesystem baselines use case-insensitive, normalised absolute **path identity**. Rename is
represented explicitly by `OldPath` and `NewPath` in reconciliation results,
but path identity cannot prove rename continuity: a rename appears as deletion
plus creation, and delete/recreate at one path is ambiguous. Reuse-safe file ID
is deferred. Registry values use their canonical hive/key/value path.

## Baseline lifecycle

`BaselineMetadata` records an ID, source, scope hash, volume/resolved-hive
identity, schema and algorithm versions, timestamps, count, optional cursors,
consistency method, observation-pass count, status and applicability.
A scan moves `Building` → `Reconciling` → `Complete`. Failure or cancellation
makes it `Invalid`. Only an applicable `Complete` baseline can be a comparison
input. Changing database, scope, source identity, schema or algorithm starts a
new lineage and marks the older valid lineage `Superseded`; it does not relabel
historical evidence as failed.

Membership is held separately from historical live observations. Members and
reconciliation results are committed in the same LiteDB transaction as the
metadata transition to `Complete`; consequently an interrupted commit cannot
publish a partial complete baseline.

Baseline members are staged in bounded transactions so bulk scans yield the
embedded writer to live admission; only the final metadata promotion is the
authority boundary. Complete generations are retained according to
`Retention:BaselineGenerations`.

The obsolete `FileDiscoveryCompleted` registry value is neither read nor used
as a snapshot gate. A missing/deleted database therefore causes an immediate
startup baseline.

## Evidence

Filesystem membership separates node type, SHA-256 content, hash state, ACL
evidence/state, named streams, nullable link count, size, NTFS change time, and explicit
system, sparse, temporary, offline, hidden and read-only attributes. Size,
change time, hidden and read-only were added with filesystem schema version 2. Directories and reparse
points are evidence nodes; reparse points are not traversed. Registry membership
supports typed raw value data and unavailable states. Configured HKCU roots are
expanded across every currently loaded SID hive; explicit HKU roots remain
literal. The resolved roots form the Registry source identity, so hive load or
unload starts a new lineage rather than producing mass create/delete results.
See ADR-0006 for attribute
semantics.

Cursorless filesystem capture scans the scope twice and then observes only the
items that differed again, up to three times. On an NTFS volume, the first scan
takes its paths from the Master File Table, which also contains items in folders
that cannot be listed. The second scan lists the folders. The file table is read
from the disk and can be slightly out of date, so neither list is trusted alone.
If the table cannot be read, a service message says so and both scans list the
folders. The consistency method in the metadata says whether at least one volume
used its file table; the service messages name each of these volumes. An item that still changes is
stored as it was last seen and stays in the comparison, so constant changes
cannot hide it. A service message gives the number of these items and the first
20 paths. The capture does not show that the whole scope stood still, which a
running host never does.

## Migration

Legacy `fileSystemChanges` and `registryChanges` remain historical observations.
They are not silently promoted to a complete baseline. The first complete scan
builds the new baseline collections; the old discovery flag remains only so an
older binary can be rolled back safely.

Current live collections are latest-state projections keyed logically by entity.
Every individual finding is retained independently in `eventOutbox` until local
Event Log delivery. Projection mutation and outbox admission share a transaction;
delivered envelopes use configured time retention while pending envelopes do not.
