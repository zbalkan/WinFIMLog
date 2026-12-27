using System;
using System.Collections.Generic;
using WinFIMLog.Data;
using WinFIMLog.IO;

namespace WinFIMLog.Events
{
    /// <summary>The stable event envelope used for durable delivery and for the event provider.</summary>
    public sealed record EventContract(
        int SchemaVersion,
        ushort EventId,
        string RecordType,
        DateTimeOffset OccurredAt,
        string RecordId,
        string ScopeHash,
        IReadOnlyDictionary<string, object?> Fields)
    {
        public const int CurrentSchemaVersion = 2;

        /// <param name="occurredAt">When it happened. Without it, the record describes the present moment.</param>
        public static EventContract Create(ushort eventId, string recordType, string recordId,
            string scopeHash, IReadOnlyDictionary<string, object?> fields, DateTimeOffset? occurredAt = null)
        {
            EventIdCatalog.Validate(eventId, recordType);
            return new(CurrentSchemaVersion, eventId, recordType,
                (occurredAt ?? DateTimeOffset.UtcNow).ToUniversalTime(), recordId,
                scopeHash, fields);
        }
    }

    /// <summary>Renders the values of named event fields.</summary>
    internal static class EventFieldFormatter
    {
        /// <summary>Longest rendered field value, including its truncation marker.</summary>
        /// <remarks>
        /// Windows discards an event above 64 KB, and a discarded record would stay in the outbox
        /// forever. No template has more than six unbounded fields, so this per-value limit keeps
        /// every event deliverable. The outbox keeps the complete value, except for long registry data.
        /// </remarks>
        internal const int MaximumValueLength = 4096;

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

        private static void AppendValue(ref PooledCharBuffer buffer, object value)
        {
            switch (value)
            {
                case string text:
                    AppendText(ref buffer, text);
                    break;
                case byte[] text:
                    // The database returns text that is not valid Unicode as bytes.
                    AppendText(ref buffer, Utf16.GetString(text));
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
                    buffer.Append(timestamp.ToUniversalTime());
                    break;
                case DateTimeOffset timestamp:
                    buffer.Append(timestamp.ToUniversalTime());
                    break;
                default:
                    AppendText(ref buffer, value.ToString() ?? string.Empty);
                    break;
            }
        }

        /// <summary>Appends text that may be controlled by whoever made the monitored change.</summary>
        /// <remarks>
        /// Registry names and data can hold line breaks and NUL. Written raw, a NUL ends the
        /// value and shifts every later field, and a line break forges lines in the readable text, so
        /// both are rendered as \uXXXX.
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
