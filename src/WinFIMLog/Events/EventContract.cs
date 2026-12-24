using System;
using System.Collections.Generic;
using WinFIMLog.IO;

namespace WinFIMLog.Events
{
    /// <summary>The stable event envelope used for durable delivery and Windows Event Log rendering.</summary>
    public sealed record EventContract(
        int SchemaVersion,
        ushort EventId,
        string RecordType,
        DateTimeOffset OccurredAt,
        string RecordId,
        string ScopeHash,
        IReadOnlyDictionary<string, object?> Fields)
    {
        public const int CurrentSchemaVersion = 1;

        /// <summary>Renders the event as a human-readable key-value record without JSON serialization.</summary>
        internal string FormatEventLogMessage() => EventLogMessageFormatter.Format(this);

        public static EventContract Create(ushort eventId, string recordType, string recordId,
            string scopeHash, IReadOnlyDictionary<string, object?> fields)
        {
            EventIdCatalog.Validate(eventId, recordType);
            return new(CurrentSchemaVersion, eventId, recordType, DateTimeOffset.UtcNow, recordId,
                scopeHash, fields);
        }

        public static bool IsSupported(int schemaVersion) => schemaVersion == CurrentSchemaVersion;
    }

    /// <summary>Formats event records directly into one final Windows Event Log message string.</summary>
    internal static class EventLogMessageFormatter
    {
        /// <summary>Longest rendered field value, including its truncation marker.</summary>
        /// <remarks>
        /// Windows rejects an event string above 31,839 characters, and a rejected record would stay
        /// in the outbox forever. No record type has more than seven unbounded fields, so this
        /// per-value limit keeps every message deliverable. The outbox keeps the complete value.
        /// </remarks>
        internal const int MaximumValueLength = 4096;

        public static string Format(EventContract record)
        {
            ArgumentNullException.ThrowIfNull(record);

            Span<char> initialBuffer = stackalloc char[512];
            var buffer = new PooledCharBuffer(initialBuffer);
            try
            {
                AppendField(ref buffer, "SchemaVersion", record.SchemaVersion, hasPrevious: false);
                AppendField(ref buffer, "EventId", record.EventId, hasPrevious: true);
                AppendField(ref buffer, "RecordType", record.RecordType, hasPrevious: true);
                AppendField(ref buffer, "OccurredAt", record.OccurredAt, hasPrevious: true);
                AppendField(ref buffer, "RecordId", record.RecordId, hasPrevious: true);
                AppendField(ref buffer, "ScopeHash", record.ScopeHash, hasPrevious: true);

                foreach (var field in record.Fields)
                {
                    AppendField(ref buffer, field.Key, field.Value, hasPrevious: true);
                }

                return buffer.ToString();
            }
            finally
            {
                buffer.Dispose();
            }
        }

        /// <summary>Renders one value for a named event field. A missing value is empty.</summary>
        internal static string FormatValue(object? value)
        {
            if (value is null)
            {
                return string.Empty;
            }

            Span<char> initialBuffer = stackalloc char[256];
            var buffer = new PooledCharBuffer(initialBuffer);
            try
            {
                AppendValue(ref buffer, value);
                return buffer.ToString();
            }
            finally
            {
                buffer.Dispose();
            }
        }

        private static void AppendField(ref PooledCharBuffer buffer, ReadOnlySpan<char> name, object? value, bool hasPrevious)
        {
            if (hasPrevious)
            {
                buffer.Append('\n');
            }

            AppendDisplayName(ref buffer, name);
            buffer.Append(": ");
            AppendValue(ref buffer, value);
        }

        private static void AppendDisplayName(ref PooledCharBuffer buffer, ReadOnlySpan<char> name)
        {
            var wasLowerCase = false;
            for (var index = 0; index < name.Length; index++)
            {
                var character = name[index];
                if (index != 0 && char.IsUpper(character) && wasLowerCase)
                {
                    buffer.Append(' ');
                }

                buffer.Append(index == 0 ? char.ToUpperInvariant(character) : character);
                wasLowerCase = char.IsLower(character);
            }
        }

        private static void AppendValue(ref PooledCharBuffer buffer, object? value)
        {
            switch (value)
            {
                case null:
                    buffer.Append("None");
                    break;
                case string text:
                    AppendText(ref buffer, text);
                    break;
                case bool boolean:
                    buffer.Append(boolean);
                    break;
                case int integer:
                    buffer.Append(integer);
                    break;
                case long integer:
                    buffer.Append(integer);
                    break;
                case ushort integer:
                    buffer.Append((int)integer);
                    break;
                case ulong integer:
                    buffer.Append(integer);
                    break;
                case double number:
                    buffer.Append(number);
                    break;
                case DateTime timestamp:
                    buffer.Append(timestamp);
                    break;
                case DateTimeOffset timestamp:
                    buffer.Append(timestamp);
                    break;
                default:
                    AppendText(ref buffer, value.ToString() ?? "None");
                    break;
            }
        }

        /// <summary>Appends text that may be controlled by whoever made the monitored change.</summary>
        /// <remarks>
        /// Registry names and data can hold line breaks and NUL. Written raw, a line break forges
        /// additional fields and a NUL ends the message early, so both are rendered as \uXXXX.
        /// </remarks>
        private static void AppendText(ref PooledCharBuffer buffer, string text)
        {
            const int escapeLength = 6;
            const int markerReserve = 48;

            // Values that cannot reach the limit even when fully escaped need no measuring.
            var limit = MaximumValueLength;
            if (text.Length > MaximumValueLength / escapeLength && RenderedLength(text) > MaximumValueLength)
            {
                limit = MaximumValueLength - markerReserve;
            }

            var written = 0;
            foreach (var character in text)
            {
                var length = MustEscape(character) ? escapeLength : 1;
                if (written + length > limit)
                {
                    buffer.Append("... [truncated, original length ");
                    buffer.Append(text.Length);
                    buffer.Append(']');
                    return;
                }

                if (length == 1)
                {
                    buffer.Append(character);
                }
                else
                {
                    buffer.Append("\\u");
                    buffer.AppendHex((ushort)character);
                }

                written += length;
            }
        }

        private static bool MustEscape(char character) =>
            char.IsControl(character) || character is '\u2028' or '\u2029';

        private static long RenderedLength(string text)
        {
            long length = text.Length;
            foreach (var character in text)
            {
                if (MustEscape(character))
                {
                    length += 5;
                }
            }

            return length;
        }
    }
}
