using System;
using System.Collections.Generic;
using System.Linq;
using WinFIMLog.Data;

namespace WinFIMLog.Events
{
    public sealed class EventOutboxRepository
    {
        // Windows makes written events readable about once a second, and each batch waits for that.
        // The publisher ends a batch earlier if its events are large.
        private const int BatchSize = 3000;

        private const int LongestDelaySeconds = 256;

        private readonly ILiteDbContext context;

        public EventOutboxRepository(ILiteDbContext context) => this.context = context;

        /// <summary>The latest time of any record, waiting or delivered. It can be ahead of a clock that was set back.</summary>
        public DateTimeOffset? Newest => Later(
            context.EventOutbox.Query().OrderByDescending(x => x.CreatedAt).FirstOrDefault()?.CreatedAt,
            Times.Delivered);

        /// <summary>The value of <see cref="Newest"/> for which a clock that was set back has been reported.</summary>
        public DateTimeOffset? ReportedNewest => Times.Reported;

        public DateTimeOffset? OldestPending => context.EventOutbox.Query()
            .OrderBy(x => x.CreatedAt).FirstOrDefault()?.CreatedAt;

        public long PendingCount => context.EventOutbox.Count();

        /// <summary>Deletes events that are in the Event Log.</summary>
        /// <remarks>
        /// Every transaction opens the database file, writes it to disk and closes it. One transaction
        /// for all items is therefore much faster than one for each.
        /// </remarks>
        public void Delivered(IReadOnlyList<EventOutboxRecord> items)
        {
            if (!context.ExecuteTransaction(() =>
            {
                foreach (var item in items)
                {
                    context.EventOutbox.Delete(item.Id);
                }

                var times = Times;
                times.Delivered = Later(items.Max(item => item.CreatedAt), times.Delivered);
                context.OutboxTimes.Upsert(times);
            }))
            {
                throw new InvalidOperationException("Could not commit Event Log delivery acknowledgement.");
            }
        }

        public void MarkNewestReported(DateTimeOffset? newest) => context.ExecuteTransaction(() =>
        {
            var times = Times;
            times.Reported = newest;
            context.OutboxTimes.Upsert(times);
        });

        /// <summary>Deletes an event that cannot be written.</summary>
        public void Discard(EventOutboxRecord item) => Delivered([item]);

        public void Enqueue(EventContract record, bool error = false) =>
                                                    EnqueueBatch(() => [(record, error)]);

        /// <param name="records">Creates the records. It runs in the transaction, so it can also read and write states.</param>
        public void EnqueueBatch(Func<IEnumerable<(EventContract Record, bool Error)>> records)
        {
            if (!context.ExecuteTransaction(() =>
            {
                foreach (var item in records())
                {
                    if (context.EventOutbox.Exists(x => x.Id == item.Record.RecordId))
                    {
                        continue;
                    }

                    context.EventOutbox.Insert(new EventOutboxRecord
                    {
                        Id = item.Record.RecordId,
                        SchemaVersion = item.Record.SchemaVersion,
                        EventId = item.Record.EventId,
                        RecordType = item.Record.RecordType,
                        OccurredAtUtcTicks = item.Record.OccurredAt.UtcTicks,
                        ScopeHash = item.Record.ScopeHash,
                        Fields = new Dictionary<string, object?>(item.Record.Fields),
                        Error = item.Error,
                        CreatedAt = DateTimeOffset.UtcNow,
                        NextAttemptAt = DateTimeOffset.MinValue
                    });
                }
            }))
            {
                throw new InvalidOperationException("The evidence/outbox transaction did not commit.");
            }
        }

        public void Failed(EventOutboxRecord item, Exception exception)
        {
            item.DeliveryAttempts++;
            item.LastError = exception.GetType().Name;
            item.NextAttemptAt = DateTimeOffset.UtcNow.AddSeconds(Math.Min(LongestDelaySeconds, 1 << Math.Min(item.DeliveryAttempts - 1, 8)));
            if (!context.ExecuteTransaction(() => context.EventOutbox.Update(item)))
            {
                throw new InvalidOperationException("Could not commit Event Log delivery failure state.");
            }
        }

        /// <remarks>
        /// The database walks the index of CreatedAt and stops at the limit. An index of another field in the
        /// condition would make it read and sort all waiting records for each batch.
        /// The next attempt must survive a restart, so it is a time of the system clock. If that clock is
        /// set back, it lies further ahead than any delay. The record is then due, not stuck.
        /// </remarks>
        public IReadOnlyList<EventOutboxRecord> Ready(DateTimeOffset now, int limit = BatchSize)
        {
            var latest = now.AddSeconds(LongestDelaySeconds);
            return context.EventOutbox.Query()
                .Where(x => x.NextAttemptAt <= now || x.NextAttemptAt > latest)
                .OrderBy(x => x.CreatedAt).Limit(limit).ToList();
        }

        private OutboxTimes Times => context.OutboxTimes.FindById(1) ?? new OutboxTimes();

        private static DateTimeOffset? Later(DateTimeOffset? one, DateTimeOffset? other) =>
            other is null || one > other ? one : other;
    }
}
