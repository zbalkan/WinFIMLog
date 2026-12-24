# ADR-0017 — SIEM integration contract

* Status: Accepted
* Date: 2026-08-16, revised 2026-12-24

## Decision

A SIEM agent reads `DeltaZulu-WinFIMLog-Monitor/Operational` and uses the named fields defined in
[ADR-0012](0012-event-contract.md). WinFIMLog guarantees the local write only, as decided in
[ADR-0007](0007-event-log-as-transport.md). Agent queueing, collector availability and retention are
operated downstream.

## Collection

Example for the Wazuh agent:

```xml
<localfile>
  <location>DeltaZulu-WinFIMLog-Monitor/Operational</location>
  <log_format>eventchannel</log_format>
</localfile>
```

Wazuh lowercases the first letter of a field name and leaves out empty fields, so `TargetObject`
becomes `win.eventdata.targetObject`. Match registry paths without regard to case, because Windows
can report a key in capitals.

Windows can also filter on a field before the event leaves the host:

```xml
<QueryList><Query Id="0"><Select Path="DeltaZulu-WinFIMLog-Monitor/Operational">
*[System[EventID=7787] and EventData[Data[@Name='ProcessName']='reg']]
</Select></Query></QueryList>
```

Windows Event Forwarding works as well. Use the `RenderedText` format, or register the provider on
the collector too, because only a host with the provider can build the readable text.

## Rules for consumers

* Select events by provider and event ID, and check the event version.
* Read fields by name. Do not parse the message.
* Deduplicate by `RecordId`, because delivery is at-least-once.
* Alert when event 7790 is missing for more than twice the configured heartbeat interval, and on
  every 7791, 7793 and 7798.
* Alert on source `.NET Runtime` in the Application log when the text starts with
  `WinFIMLog could not write to its Event Log channel`.

## Operational checks

After a clean install, check the channel with
`wevtutil gl DeltaZulu-WinFIMLog-Monitor/Operational`. It must be enabled, and its descriptor
must grant write access only to SYSTEM and the service SID. `scripts/phase5-event-channel-test.ps1` performs this check.
`scripts/event-provider-test.ps1` also covers field names, hostile data, the largest event, and
recovery after the channel was disabled.
