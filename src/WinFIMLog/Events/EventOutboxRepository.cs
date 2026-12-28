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

        /// <summary>Time of the newest record, including those already delivered.</summary>
        public DateTimeOffset? Newest => context.EventOutbox.Query()
            .OrderByDescending(x => x.CreatedAt).FirstOrDefault()?.CreatedAt;

        public DateTimeOffset? OldestPending => context.EventOutbox.Query()
            .Where(x => x.DeliveredAt == null).OrderBy(x => x.CreatedAt).FirstOrDefault()?.CreatedAt;

        public long PendingCount => context.EventOutbox.Count(x => x.DeliveredAt == null);

        public int DeleteDeliveredBefore(DateTimeOffset cutoff)
        {
            var deleted = 0;
            if (!context.ExecuteTransaction(() => deleted =
                context.EventOutbox.DeleteMany(x => x.DeliveredAt != null && x.DeliveredAt < cutoff)))
            {
                throw new InvalidOperationException("Could not commit Event Log outbox retention.");
            }

            return deleted;
        }

        /// <remarks>
        /// Every transaction opens the database file, writes it to disk and closes it. One transaction
        /// for all items is therefore much faster than one for each.
        /// </remarks>
        public void Delivered(IReadOnlyList<EventOutboxRecord> items)
        {
            foreach (var item in items)
            {
                item.DeliveryAttempts++;
                item.DeliveredAt = DateTimeOffset.UtcNow;
                item.LastError = null;
            }

            try
            {
                if (!context.ExecuteTransaction(() => context.EventOutbox.Update(items)))
                {
                    throw new InvalidOperationException("Could not commit Event Log delivery acknowledgement.");
                }
            }
            catch
            {
                // The records are still pending in the database. Saving them as failed must not mark them delivered.
                foreach (var item in items)
                {
                    item.DeliveryAttempts--;
                    item.DeliveredAt = null;
                }

                throw;
            }
        }

        public void DiscardInvalid(EventOutboxRecord item, string reason)
        {
            item.DeliveryAttempts++;
            item.DeliveredAt = DateTimeOffset.UtcNow;
            item.LastError = reason;
            if (!context.ExecuteTransaction(() => context.EventOutbox.Update(item)))
            {
                throw new InvalidOperationException("Could not commit invalid Event Log outbox record state.");
            }
        }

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
        /// The next attempt must survive a restart, so it is a time of the system clock. If that clock is
        /// set back, it lies further ahead than any delay. The record is then due, not stuck.
        /// </remarks>
        public IReadOnlyList<EventOutboxRecord> Ready(DateTimeOffset now, int limit = BatchSize)
        {
            var latest = now.AddSeconds(LongestDelaySeconds);
            return context.EventOutbox.Query()
                .Where(x => x.DeliveredAt == null && (x.NextAttemptAt <= now || x.NextAttemptAt > latest))
                .OrderBy(x => x.CreatedAt).Limit(limit).ToList();
        }
    }
}
