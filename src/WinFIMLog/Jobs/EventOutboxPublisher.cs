using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WinFIMLog.Events;
using WinFIMLog.IO;

namespace WinFIMLog.Jobs
{
    internal sealed class EventOutboxPublisher(
        EventOutboxRepository outbox,
        IEventRecordWriter writer,
        ILogger<EventOutboxPublisher> logger) : BackgroundService
    {
        // Windows drops events when too much is written at once. This happened with 42 MB, but not with 25 MB.
        private const int LargestBatchBytes = 10 * 1024 * 1024;

        private static readonly TimeSpan DatabaseRetryDelay = TimeSpan.FromSeconds(5);

        internal bool PublishReady()
        {
            var worked = false;
            var unconfirmed = new List<EventOutboxRecord>();
            var started = DateTimeOffset.UtcNow;
            var bytes = 0;
            foreach (var item in outbox.Ready(DateTimeOffset.UtcNow))
            {
                if (bytes >= LargestBatchBytes)
                {
                    break;
                }

                worked = true;
                if (string.IsNullOrWhiteSpace(item.RecordType))
                {
                    outbox.DiscardInvalid(item, "EmptyRecordType");
                    logger.LogWarning(
                        "Event outbox record {RecordId} has an empty record type and was discarded",
                        item.Id);
                    continue;
                }
                try
                {
                    bytes += writer.Write(item.ToEventContract(), item.Error);
                    unconfirmed.Add(item);
                }
                catch (Exception exception)
                {
                    Fail(item, exception);
                }
            }

            Confirm(unconfirmed, started);
            return worked;
        }

        // Confirmation is batched because an event becomes readable only after the session flushes.
        private void Confirm(List<EventOutboxRecord> items, DateTimeOffset writtenSince)
        {
            if (items.Count == 0)
            {
                return;
            }

            IReadOnlySet<string> recorded = new HashSet<string>();
            Exception failure = new IOException("The event was written but is not in the Event Log.");
            try
            {
                recorded = writer.FindRecorded(items.ConvertAll(item => item.Id), writtenSince);
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            foreach (var item in items.Where(item => !recorded.Contains(item.Id)))
            {
                Fail(item, failure);
            }

            var confirmed = items.FindAll(item => recorded.Contains(item.Id));
            if (confirmed.Count == 0)
            {
                return;
            }

            try
            {
                outbox.Delivered(confirmed);
            }
            catch (Exception exception)
            {
                foreach (var item in confirmed)
                {
                    Fail(item, exception);
                }
            }
        }

        private void Fail(EventOutboxRecord item, Exception exception)
        {
            outbox.Failed(item, exception);
            logger.LogError(exception,
                "Event outbox record {RecordId} delivery attempt {Attempt} failed",
                item.Id, item.DeliveryAttempts);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var delay = DatabaseRetryDelay;
                try
                {
                    delay = PublishReady() ? TimeSpan.Zero : TimeSpan.FromMilliseconds(250);
                }
                catch (Exception exception)
                {
                    // An exception that leaves this method stops the whole service.
                    logger.LogError(exception, "The event outbox could not be read or updated");
                }

                await Task.Delay(delay, stoppingToken);
            }
        }
    }
}
