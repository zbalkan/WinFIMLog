using System;
using System.Collections.Generic;
using System.Linq;

namespace WinFIMLog.Events
{
    /// <summary>Field order of the manifest templates in WinFIMLog.man.</summary>
    /// <remarks>
    /// ETW payloads carry values without names. Windows takes the names from the template by
    /// position, so a difference between this order and the manifest would mislabel evidence.
    /// </remarks>
    internal static class EventSchemas
    {
        /// <summary>Position of the record ID, which every template keeps so delivery can be confirmed.</summary>
        internal const int RecordIdIndex = 1;

        internal const string RecordIdField = "RecordId";

        private static readonly Dictionary<string, string[]> Templates = new(StringComparer.Ordinal)
        {
            ["FileSystemFinding"] =
            [
                "OccurredAt", RecordIdField, "ScopeHash", "Operation", "TargetFilename",
                "PreviousFilename", "ObjectType", "CurrentHash", "PreviousHash", "CurrentSizeBytes",
                "PreviousSizeBytes", "CurrentAcl", "PreviousAcl", "RenameCorrelationMethod",
                "RenameCorrelationConfidence", "AttributionStatus", "AttributionMethod",
                "AttributionConfidence", "AttributionSourceTimestamp", "AttributionMissingReason",
                "ProcessId", "ProcessName", "Image", "UserSid", "User", "OccurredAtSource"
            ],
            ["RegistryFinding"] =
            [
                "OccurredAt", RecordIdField, "ScopeHash", "Operation", "TargetObject", "Hive",
                "ValueName", "Details", "EvidenceStatus", "EvidenceMissingReason", "CurrentAcl",
                "PreviousAcl", "AttributionStatus", "AttributionMethod", "AttributionConfidence",
                "AttributionSourceTimestamp", "AttributionMissingReason", "ProcessId",
                "ProcessName", "Image", "UserSid", "User", "OccurredAtSource"
            ],
            ["BaselineFinding"] =
            [
                "OccurredAt", RecordIdField, "ScopeHash", "BaselineId", "Source", "Operation",
                "Identity", "PreviousPath", "CurrentPath", "DetectedAt", "OccurredAtSource"
            ],
            ["Health"] =
            [
                "OccurredAt", RecordIdField, "ScopeHash", "QueueDepth", "OldestItemAgeMs",
                "Accepted", "Processed", "Dropped", "EnrichmentFailures",
                "FileSystemSnapshotRunning", "FileSystemSnapshotFailures",
                "FileSystemSnapshotLastSuccess", "FileSystemSnapshotLastDurationMs",
                "RegistrySnapshotRunning", "RegistrySnapshotFailures",
                "RegistrySnapshotLastSuccess", "RegistrySnapshotLastDurationMs",
                "EventOutboxPending", "EventOutboxOldestAgeMs", "DatabaseBytes",
                "DatabaseVolumeFreeBytes"
            ],
            ["CoverageGap"] =
            [
                "OccurredAt", RecordIdField, "ScopeHash", "Source", "Scope", "Reason", "LostCount"
            ],
            ["SourceRecovered"] =
            [
                "OccurredAt", RecordIdField, "ScopeHash", "Source", "Scope", "Action"
            ],
            ["SinkFailure"] =
            [
                "OccurredAt", RecordIdField, "ScopeHash", "Sink", "Reason", "Attempt"
            ],
            ["ConfigurationChanged"] =
            [
                "OccurredAt", RecordIdField, "ScopeHash", "PreviousScopeHash", "CurrentScopeHash"
            ],
            ["SecurityAuditAttribution"] =
            [
                "OccurredAt", RecordIdField, "ScopeHash", "NativeEventId", "NativeProvider",
                "SubjectUserSid", "SubjectUserName", "ObjectName", "OldValue", "NewValue",
                "NativeEvidence"
            ],
            ["TpmIntegrityUnavailable"] =
            [
                "OccurredAt", RecordIdField, "ScopeHash", "Scope", "Reason", "FallbackAlgorithm"
            ],
            ["ClockChanged"] =
            [
                "OccurredAt", RecordIdField, "ScopeHash", "Reason", "PreviousTime", "CurrentTime", "DifferenceMs",
                "PreviousTimeZone", "CurrentTimeZone", "PreviousUtcOffsetMinutes", "CurrentUtcOffsetMinutes"
            ],
            ["ServiceMessage"] =
            [
                "OccurredAt", RecordIdField, "Component", "Message", "Exception"
            ]
        };

        internal static IReadOnlyCollection<string> RecordTypes => Templates.Keys;

        internal static bool TryGetFields(string recordType, out IReadOnlyList<string> fields)
        {
            fields = Templates.GetValueOrDefault(recordType) ?? [];
            return fields.Count != 0;
        }

        /// <summary>Renders the record's values in template order. A missing value is empty.</summary>
        internal static string[] Values(EventContract record)
        {
            if (!TryGetFields(record.RecordType, out var fields))
            {
                throw new ArgumentException($"Record type '{record.RecordType}' has no manifest template.", nameof(record));
            }

            // Dropping an unknown field would deliver the event with silently missing evidence.
            foreach (var name in record.Fields.Keys)
            {
                if (!fields.Contains(name))
                {
                    throw new ArgumentException($"Field '{name}' is not in the '{record.RecordType}' template.", nameof(record));
                }
            }

            var values = new string[fields.Count];
            for (var index = 0; index < values.Length; index++)
            {
                values[index] = EventFieldFormatter.FormatValue(fields[index] switch
                {
                    "OccurredAt" => record.OccurredAt,
                    RecordIdField => record.RecordId,
                    "ScopeHash" => record.ScopeHash,
                    var name => record.Fields.GetValueOrDefault(name)
                });
            }

            return values;
        }
    }
}
