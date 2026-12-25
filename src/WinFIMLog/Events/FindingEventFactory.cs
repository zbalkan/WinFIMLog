using System;
using System.Collections.Generic;
using WinFIMLog.FIM;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Events
{
    internal static class FindingEventFactory
    {
        internal static EventContract FileSystem(FileSystemChange change)
        {
            var eventId = change.ChangeCategory switch
            {
                ChangeCategory.Created => EventIdCatalog.FileSystemCreated,
                ChangeCategory.Changed => EventIdCatalog.FileSystemChanged,
                ChangeCategory.Deleted => EventIdCatalog.FileSystemDeleted,
                _ => throw new ArgumentOutOfRangeException(nameof(change), "Discovery is not an Event Log finding.")
            };
            return EventContract.Create(eventId, "FileSystemFinding", change.Id, change.ScopeHash,
                new Dictionary<string, object?>
                {
                    ["Operation"] = FileSystemOperation(change),
                    ["TargetFilename"] = change.Entity,
                    ["PreviousFilename"] = change.OldPath,
                    ["ObjectType"] = change.ObjectType.ToString(),
                    ["CurrentHash"] = change.CurrentHash,
                    ["PreviousHash"] = change.PreviousHash,
                    ["CurrentSizeBytes"] = change.CurrentSizeBytes,
                    ["PreviousSizeBytes"] = change.PreviousSizeBytes,
                    ["CurrentAcl"] = change.ACLs,
                    ["PreviousAcl"] = change.PreviousACL,
                    ["RenameCorrelationMethod"] = change.OldPath is not null ? "RuntimeAdjacentBufferPair" : null,
                    ["RenameCorrelationConfidence"] = change.OldPath is not null ? "Low" : null,
                    ["AttributionStatus"] = change.AttributionStatus.ToString(),
                    ["AttributionMethod"] = change.AttributionMethod,
                    ["AttributionConfidence"] = change.AttributionConfidence,
                    ["AttributionSourceTimestamp"] = Text(change.AttributionSourceTimestamp),
                    ["AttributionMissingReason"] = change.AttributionMissingReason,
                    ["ProcessId"] = change.ProcessID,
                    ["ProcessName"] = change.ProcessName,
                    ["Image"] = change.Image,
                    ["UserSid"] = change.UserSID,
                    ["User"] = change.Username,
                    ["OccurredAtSource"] = change.DateTimeSource
                }, change.DateTime);
        }

        internal static EventContract Registry(RegistryChange change)
        {
            var eventId = change.ChangeCategory switch
            {
                ChangeCategory.Created => EventIdCatalog.RegistryCreated,
                ChangeCategory.Changed => EventIdCatalog.RegistryChanged,
                ChangeCategory.Deleted => EventIdCatalog.RegistryDeleted,
                _ => throw new ArgumentOutOfRangeException(nameof(change), "Unsupported Registry change category.")
            };
            return EventContract.Create(eventId, "RegistryFinding", change.Id, change.ScopeHash,
                new Dictionary<string, object?>
                {
                    ["Operation"] = change.ChangeCategory switch
                    {
                        ChangeCategory.Created => "Created",
                        ChangeCategory.Changed => "Modified",
                        ChangeCategory.Deleted => "Deleted",
                        _ => "Other"
                    },
                    ["TargetObject"] = AbbreviateRoot(change.Entity),
                    ["Hive"] = change.Hive,
                    ["ValueName"] = change.ValueName,
                    ["Details"] = change.ValueData,
                    ["EvidenceStatus"] = change.EvidenceStatus,
                    ["EvidenceMissingReason"] = change.EvidenceMissingReason,
                    ["CurrentAcl"] = change.ACLs,
                    ["PreviousAcl"] = change.PreviousACL,
                    ["AttributionStatus"] = change.AttributionStatus.ToString(),
                    ["AttributionMethod"] = change.AttributionMethod,
                    ["AttributionConfidence"] = change.AttributionConfidence,
                    ["AttributionSourceTimestamp"] = Text(change.AttributionSourceTimestamp),
                    ["AttributionMissingReason"] = change.AttributionMissingReason,
                    ["ProcessId"] = change.ProcessID,
                    ["ProcessName"] = change.ProcessName,
                    ["Image"] = change.Image,
                    ["UserSid"] = change.UserSID,
                    ["User"] = change.Username,
                    ["OccurredAtSource"] = change.DateTimeSource
                }, change.DateTime);
        }

        internal static EventContract Baseline(BaselineMetadata baseline, ReconciliationResult result)
        {
            var isRegistry = baseline.Source == BaselineSource.Registry;
            return EventContract.Create(EventIdCatalog.BaselineFinding, "BaselineFinding", result.Id, baseline.ScopeHash,
                new Dictionary<string, object?>
                {
                    ["BaselineId"] = baseline.Id,
                    ["Source"] = baseline.Source.ToString(),
                    ["Operation"] = result.Change == ReconciliationChange.Changed ? "Modified" : result.Change.ToString(),
                    ["Identity"] = result.Identity,
                    ["PreviousPath"] = isRegistry && result.OldPath is not null ? AbbreviateRoot(result.OldPath) : result.OldPath,
                    ["CurrentPath"] = isRegistry && result.NewPath is not null ? AbbreviateRoot(result.NewPath) : result.NewPath,
                    ["DetectedAt"] = Text(result.DetectedAt),
                    ["OccurredAtSource"] = EventTime.Detection
                }, result.DetectedAt);
        }

        // The database would cut a time to milliseconds, so the outbox gets the final text.
        private static string? Text(DateTimeOffset? time) => time is null ? null : EventFieldFormatter.FormatValue(time);

        // Sysmon and the rules written for it use the short root key names.
        private static string AbbreviateRoot(string key)
        {
            ReadOnlySpan<(string Name, string Short)> roots =
            [
                ("HKEY_LOCAL_MACHINE", "HKLM"),
                ("HKEY_USERS", "HKU"),
                ("HKEY_CURRENT_USER", "HKCU"),
                ("HKEY_CLASSES_ROOT", "HKCR"),
                ("HKEY_CURRENT_CONFIG", "HKCC")
            ];
            foreach (var (name, shortName) in roots)
            {
                if (key.StartsWith(name, StringComparison.OrdinalIgnoreCase) &&
                    (key.Length == name.Length || key[name.Length] == '\\'))
                {
                    return string.Concat(shortName, key.AsSpan(name.Length));
                }
            }

            return key;
        }

        private static string FileSystemOperation(FileSystemChange change) =>
            change.OldPath is not null && change.NewPath is not null
                ? "RenamedOrMoved"
                : change.ChangeCategory switch
                {
                    ChangeCategory.Created => "Created",
                    ChangeCategory.Changed => "Modified",
                    ChangeCategory.Deleted => "Deleted",
                    _ => "Other"
                };
    }
}
