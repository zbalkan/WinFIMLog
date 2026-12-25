using System;
using System.Collections.Generic;
using System.Linq;
using WinFIMLog.Data;

namespace WinFIMLog.Events
{
    public sealed class EventOutboxRepository
    {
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

        public void Delivered(EventOutboxRecord item)
        {
            item.DeliveryAttempts++;
            item.DeliveredAt = DateTimeOffset.UtcNow;
            item.LastError = null;
            try
            {
                if (!context.ExecuteTransaction(() => context.EventOutbox.Update(item)))
                {
                    throw new InvalidOperationException("Could not commit Event Log delivery acknowledgement.");
                }
            }
            catch
            {
                // The record is still pending in the database. Saving it as failed must not mark it delivered.
                item.DeliveryAttempts--;
                item.DeliveredAt = null;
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
                                                    EnqueueBatch([(record, error)]);

        public void EnqueueBatch(IEnumerable<(EventContract Record, bool Error)> records, Action? projection = null)
        {
            // Most callers already build a list. Reuse it instead of duplicating the batch and
            // briefly retaining two arrays containing the same records.
            var materialised = records as IReadOnlyList<(EventContract Record, bool Error)> ?? records.ToList();
            if (!context.ExecuteTransaction(() =>
            {
                projection?.Invoke();
                foreach (var item in materialised)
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
                        OccurredAt = item.Record.OccurredAt,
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
        public IReadOnlyList<EventOutboxRecord> Ready(DateTimeOffset now, int limit = 200)
        {
            var latest = now.AddSeconds(LongestDelaySeconds);
            return context.EventOutbox.Query()
                .Where(x => x.DeliveredAt == null && (x.NextAttemptAt <= now || x.NextAttemptAt > latest))
                .OrderBy(x => x.CreatedAt).Limit(limit).ToList();
        }
    }
}
