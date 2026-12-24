using System;
using System.Collections.Generic;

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

        private static readonly string[] RegistryFinding =
        [
            "OccurredAt", RecordIdField, "ScopeHash", "Operation", "TargetObject", "Hive", "ValueName",
            "Details", "EvidenceStatus", "EvidenceMissingReason", "CurrentAcl", "PreviousAcl",
            "AttributionStatus", "AttributionMethod", "AttributionConfidence",
            "AttributionSourceTimestamp", "AttributionMissingReason", "ProcessId", "Image", "UserSid",
            "User"
        ];

        internal static bool TryGetFields(string recordType, out IReadOnlyList<string> fields)
        {
            fields = recordType == "RegistryFinding" ? RegistryFinding : [];
            return fields.Count != 0;
        }

        /// <summary>Renders the record's values in template order. A missing value is empty.</summary>
        internal static string[] Values(EventContract record)
        {
            if (!TryGetFields(record.RecordType, out var fields))
            {
                throw new ArgumentException($"Record type '{record.RecordType}' has no manifest template.", nameof(record));
            }

            var values = new string[fields.Count];
            for (var index = 0; index < values.Length; index++)
            {
                values[index] = EventLogMessageFormatter.FormatValue(fields[index] switch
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
