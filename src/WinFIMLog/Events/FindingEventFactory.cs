using System;
using System.Collections.Generic;
using WinFIMLog.FIM;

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
                    ["category"] = change.ChangeCategory.ToString(),
                    ["operation"] = FileSystemOperation(change),
                    ["path"] = change.Entity,
                    ["oldPath"] = change.OldPath,
                    ["newPath"] = change.NewPath,
                    ["currentHash"] = change.CurrentHash,
                    ["previousHash"] = change.PreviousHash,
                    ["currentSizeBytes"] = change.CurrentSizeBytes,
                    ["previousSizeBytes"] = change.PreviousSizeBytes,
                    ["currentAcl"] = change.ACLs,
                    ["previousAcl"] = change.PreviousACL,
                    ["objectType"] = change.ObjectType.ToString(),
                    ["renameCorrelationMethod"] = change.OldPath is not null ? "RuntimeAdjacentBufferPair" : null,
                    ["renameCorrelationConfidence"] = change.OldPath is not null ? "Low" : null,
                    ["attributionStatus"] = change.AttributionStatus.ToString(),
                    ["attributionMethod"] = change.AttributionMethod,
                    ["attributionConfidence"] = change.AttributionConfidence,
                    ["attributionSourceTimestamp"] = change.AttributionSourceTimestamp,
                    ["attributionMissingReason"] = change.AttributionMissingReason,
                    ["processSequenceNumber"] = change.ProcessSequenceNumber,
                    ["processId"] = change.ProcessID,
                    ["processName"] = change.ProcessName,
                    ["userSid"] = change.UserSID,
                    ["username"] = change.Username
                });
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
                    ["AttributionSourceTimestamp"] = change.AttributionSourceTimestamp,
                    ["AttributionMissingReason"] = change.AttributionMissingReason,
                    ["ProcessId"] = change.ProcessID,
                    ["Image"] = change.Image,
                    ["UserSid"] = change.UserSID,
                    ["User"] = change.Username
                });
        }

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
