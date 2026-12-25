# ADR-0002 — Per-user registry scope

* **Status:** Accepted
* **Date:** 2026-08-16

## Context

Kernel registry ETW reports a loaded user hive as `HKEY_USERS\<SID>`, while administrators commonly express per-user policy as `HKEY_CURRENT_USER`. Treating those names literally made the configured Run keys ineffective for most ETW observations.

## Decision

`HKEY_CURRENT_USER` means the corresponding path in **every loaded user SID hive**. WinFIMLog normalises an ETW name of `HKEY_USERS\<SID>\<path>` to `HKEY_CURRENT_USER\<path>` for matching only. A SID component must begin `S-1-`; other hives are not implied. Windows stores the hive of the system account as `.DEFAULT`, which WinFIMLog names `S-1-5-18`, and the classes of a user as `<SID>_Classes`, which it names `<SID>\Software\Classes`. The event keeps the user SID and shortens only the root name, as in `HKU\<SID>\<path>`.

An explicitly configured `HKEY_USERS` path selects only that path or SID. Its real and its common name, as described above, select the same key. Exclusions use the same rules and take precedence over inclusions.

## Consequences

The effective HKCU scope changes as user hives load and unload. The service observes loaded hives only and does not load offline profiles. Each Registry baseline records its concrete resolved SID-root manifest; a logon or logoff starts a distinct lineage and cannot appear as mass value creation or deletion. Operators requiring one particular account configure its explicit `HKEY_USERS\<SID>` path.
