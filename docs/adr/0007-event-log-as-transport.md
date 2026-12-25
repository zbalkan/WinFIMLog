# ADR-0007 — Event Log as transport

* Status: Superseded in part by ADR-0008; format and channel revised for 0.2.0
* Date: 2026-08-16, revised 2026-12-24

## Decision

Delivery responsibility ends when a record is stored in the local WinFIMLog channel.
Downstream acknowledgement is not part of the guarantee. ADR-0008 adds a local outbox, and
collectors must alert on missing health records.

WinFIMLog registers its own event provider, `DeltaZulu-WinFIMLog-Monitor`, with an
instrumentation manifest. All findings, health records and service messages go to one channel,
`DeltaZulu-WinFIMLog-Monitor/Operational`. The service writes only the values. Windows takes the
field names from the manifest and builds the readable text from the same fields, so a SIEM reads
named fields without parsing the message.

`EventWrite` reports success even when Windows does not store the event. The outbox therefore
marks a record as delivered only after it has read the `RecordId` back from the channel.

The channel uses custom isolation because Windows enforces its write permission only then. It allows
SYSTEM and the service SID to write, and Administrators and Event Log Readers to read. Tests on
Windows show that an ordinary user cannot write an event, but an administrator can. The channel holds
128 MB and overwrites its oldest events. A collector that is offline until the channel wraps loses
events after the local delivery boundary.

## Alternatives

* **Classic Event Log with text or JSON in the message.** It needs no resource DLL, but the SIEM
  sees one opaque string and needs a WinFIMLog-specific parser.
* **Separate operational, baseline and diagnostic logs.** They need three subscriptions and add no
  isolation that event IDs do not already give.

## Consequences

Deployment needs `WinFIMLog.EventProvider.dll` and `WinFIMLog.man` next to the executable. Windows
reads the names and message texts from the DLL. The executable itself registers the
provider after service creation and before start, and removes it during uninstall. The package contains no
scripts, because a policy that allows only signed scripts would block the installation.

Service messages do not pass the outbox, because the outbox logs its own failures. They are therefore
best effort: Windows can drop one without telling the service. Findings, coverage gaps and health
records always pass the outbox. While the
channel is unavailable, at most one warning or error per minute goes to the Application log with
the source `.NET Runtime`.

Building the provider needs `mc.exe` and `rc.exe` from the Windows SDK.
