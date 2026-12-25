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

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await WatchAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Monitoring must go on without this. An exception that leaves here stops the service.
                logger.LogError(exception, "Clock changes are not reported until the service is restarted");
            }
        }

        private async Task WatchAsync(CancellationToken stoppingToken)
        {
            var now = Moment.Now;
            var zone = WindowsTimeZone.Read();
            if (ClockWatch.BehindRecords(now, outbox.Newest, zone) is { } behind)
            {
                health.ClockChanged(behind);
            }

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
