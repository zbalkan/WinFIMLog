using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WinFIMLog.Events;
using WinFIMLog.IO;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Jobs
{
    internal sealed class BaselineFindingPublisher(
        BaselineRepository repository,
        ILocalEventSink eventSink,
        ILogger<BaselineFindingPublisher> logger) : BackgroundService
    {
        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

        internal bool PublishPending()
        {
            var worked = false;
            foreach (var result in repository.PendingResults())
            {
                var baseline = repository.Find(result.BaselineId);
                if (baseline is null)
                {
                    continue;
                }

                worked = true;
                try
                {
                    eventSink.Write(FindingEventFactory.Baseline(baseline, result));
                    repository.RecordDeliveryAttempt(result, true);
                }
                catch
                {
                    repository.RecordDeliveryAttempt(result, false);
                    throw;
                }
            }
            return worked;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var delay = RetryDelay;
                try
                {
                    delay = PublishPending() ? TimeSpan.Zero : TimeSpan.FromMilliseconds(500);
                }
                catch (Exception exception)
                {
                    // An exception that leaves this method stops the whole service.
                    logger.LogError(exception, "Baseline findings could not be read or updated and remain pending");
                }

                await Task.Delay(delay, stoppingToken);
            }
        }
    }
}
