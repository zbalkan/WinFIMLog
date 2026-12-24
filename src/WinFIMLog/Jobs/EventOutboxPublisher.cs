using System;
using System.Collections.Generic;
using System.IO;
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
        internal bool PublishReady()
        {
            var worked = false;
            var unconfirmed = new List<EventOutboxRecord>();
            foreach (var item in outbox.Ready(DateTimeOffset.UtcNow))
            {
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
                    var record = item.ToEventContract();
                    writer.Write(record, item.Error);
                    if (writer.NeedsConfirmation(record))
                    {
                        unconfirmed.Add(item);
                    }
                    else
                    {
                        outbox.Delivered(item);
                    }
                }
                catch (Exception exception)
                {
                    Fail(item, exception);
                }
            }

            Confirm(unconfirmed);
            return worked;
        }

        // Confirmation is batched because an event becomes readable only after the session flushes.
        private void Confirm(List<EventOutboxRecord> items)
        {
            if (items.Count == 0)
            {
                return;
            }

            IReadOnlySet<string> recorded = new HashSet<string>();
            Exception failure = new IOException("The event was written but is not in the Event Log.");
            try
            {
                recorded = writer.FindRecorded(items.ConvertAll(item => item.Id));
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            foreach (var item in items)
            {
                if (recorded.Contains(item.Id))
                {
                    outbox.Delivered(item);
                }
                else
                {
                    Fail(item, failure);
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
                var worked = PublishReady();
                if (!worked)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), stoppingToken);
                }
            }
        }
    }
}
