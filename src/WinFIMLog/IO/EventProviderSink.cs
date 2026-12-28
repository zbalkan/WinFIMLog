using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using WinFIMLog.Events;

namespace WinFIMLog.IO
{
    /// <summary>Writes records with named fields through the registered WinFIMLog event provider.</summary>
    internal sealed class EventProviderSink(IEventProviderChannel channel, TimeSpan confirmationTimeout) : IEventRecordWriter
    {
        // Windows stamps events with its own clock reading, which can differ slightly from the caller's.
        private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(1);

        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(200);

        public int Write(EventContract record, bool error = false)
        {
            EventIdCatalog.Validate(record.EventId, record.RecordType);
            var values = EventSchemas.Values(record);
            channel.Write(record.EventId, checked((byte)record.SchemaVersion),
                Level(EventIdCatalog.EntryType(record.EventId, error)), values);
            return values.Sum(value => value.Length) * sizeof(char);
        }

        /// <summary>Waits until the records can be read from the channel.</summary>
        /// <remarks>
        /// EventWrite reports success even when the Event Log service does not store the event, so
        /// its result is not evidence of delivery.
        /// </remarks>
        public IReadOnlySet<string> FindRecorded(IReadOnlyCollection<string> recordIds, DateTimeOffset writtenSince)
        {
            var missing = recordIds.ToHashSet(StringComparer.Ordinal);
            var recorded = new HashSet<string>(StringComparer.Ordinal);
            var elapsed = Stopwatch.StartNew();
            while (true)
            {
                foreach (var recordId in channel.RecordIdsSince(writtenSince - ClockTolerance))
                {
                    if (missing.Remove(recordId))
                    {
                        recorded.Add(recordId);
                        if (missing.Count == 0)
                        {
                            return recorded;
                        }
                    }
                }

                if (elapsed.Elapsed >= confirmationTimeout)
                {
                    return recorded;
                }

                Thread.Sleep(PollInterval);
            }
        }

        private static byte Level(EventLogEntryType type) => type switch
        {
            EventLogEntryType.Error => 2,
            EventLogEntryType.Warning => 3,
            _ => 4
        };
    }
}
