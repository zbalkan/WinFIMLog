using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WinFIMLog.Events;
using WinFIMLog.Health;
using WinFIMLog.Utils;

namespace WinFIMLog.Jobs
{
    /// <summary>Reports each change of the clock, so that the times of other events can be judged.</summary>
    internal sealed class ClockMonitor(IHealthReporter health, EventOutboxRepository outbox, ILogger<ClockMonitor> logger) : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await WatchAsync(stoppingToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // An exception that leaves here stops the service.
                    logger.LogError(exception, "The clock could not be watched. Clock changes in the next minute can be missed");
                    await Task.Delay(RetryDelay, stoppingToken);
                }
            }
        }

        /// <summary>Reports a clock that was set back while the service was stopped.</summary>
        internal void CompareWithRecords(Moment now, TimeZoneState zone)
        {
            // Every start finds the same newest event, so its time is reported only once.
            var newest = outbox.Newest;
            if (newest != outbox.ReportedNewest && ClockWatch.BehindRecords(now, newest, zone) is { } behind)
            {
                health.ClockChanged(behind);
                outbox.MarkNewestReported(newest);
            }
        }

        private async Task WatchAsync(CancellationToken stoppingToken)
        {
            var now = Moment.Now;
            var zone = WindowsTimeZone.Read();
            CompareWithRecords(now, zone);

            var watch = new ClockWatch(now, zone);
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(Interval, stoppingToken);
                foreach (var change in watch.Observe(Moment.Now, WindowsTimeZone.Read()))
                {
                    health.ClockChanged(change);
                }
            }
        }
    }
}
