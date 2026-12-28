using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WinFIMLog.FIM;
using WinFIMLog.Health;

namespace WinFIMLog.Jobs
{
    internal sealed class FileSystemEnrichmentWorker : BackgroundService
    {
        // The longest wait for attribution. It is spent at most once per batch, not per event.
        private static readonly TimeSpan AttributionTimeout = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan NormalizationWindow = TimeSpan.FromMilliseconds(75);
        private readonly FileSystemEventAttributionMonitor _attribution;
        private readonly FileSystemCaptureQueue _capture;
        private readonly IHealthReporter _health;
        private readonly ILogger<FileSystemEnrichmentWorker> _logger;
        private readonly IBuffer<FileSystemChange> _output;
        private readonly Settings _settings;

        public FileSystemEnrichmentWorker(FileSystemCaptureQueue capture,
            IBuffer<FileSystemChange> output, Settings settings, IHealthReporter health,
            ILogger<FileSystemEnrichmentWorker> logger)
        {
            _capture = capture;
            _output = output;
            _settings = settings;
            _health = health;
            _logger = logger;
            _attribution = new FileSystemEventAttributionMonitor(logger, settings);
        }

        public override void Dispose()
        {
            _attribution.Dispose();
            base.Dispose();
        }

        public override Task StartAsync(CancellationToken cancellationToken)
        {
            _attribution.Start();
            return base.StartAsync(cancellationToken);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // A watcher notification means the namespace change occurred; it does not mean the
            // originating DELETE-capable handle has closed. Use a small, bounded window to fold
            // the accompanying Changed burst into the logical create/rename rather than waiting
            // (potentially forever) for the handle to close.
            while (await _capture.WaitToReadAsync())
            {
                var pending = new List<RawFileSystemNotification>();
                while (_capture.TryRead(out var raw))
                {
                    pending.Add(raw);
                }

                await Task.Delay(NormalizationWindow, CancellationToken.None);
                while (_capture.TryRead(out var raw))
                {
                    pending.Add(raw);
                }

                await _attribution.CatchUpAsync(AttributionTimeout);

                var succeeded = true;
                foreach (var raw in FileSystemNotificationWindow.Normalize(pending))
                {
                    if (raw.NeedsConfirmation &&
                        !FileChangeTime.Confirms(FileChangeTime.TryGet(raw.FullPath), raw.CapturedAt.Utc))
                    {
                        continue;
                    }

                    try { await EnrichAsync(raw); }
                    catch (Exception exception)
                    {
                        succeeded = false;
                        _logger.LogError(exception, "Could not enrich filesystem notification for {Path}", raw.FullPath);
                        _health.CoverageGap("FileSystemEnrichment", raw.FullPath, $"NotificationFailed:{exception.GetType().Name}");
                    }
                }
                _attribution.CompleteBatch();
                for (var index = 0; index < pending.Count; index++) _capture.Complete(succeeded);
            }
        }

        private async Task EnrichAsync(RawFileSystemNotification raw)
        {
            var configuration = _settings.Capture();
            // Retain the namespace observation even if a short-lived object has vanished before
            // enrichment. Basic watcher notifications cannot recover its metadata after the fact.
            var change = FileSystemChange.FromPath(raw.FullPath, raw.Category, configuration.HashLimitMB,
                configuration.ScopeHash, retainMissing: true);
            if (change == null)
            {
                return;
            }

            change.DateTime = raw.CapturedAt.Utc;
            change.OldPath = raw.OldPath;
            change.NewPath = raw.NewPath;

            // Correlation, hashing and ACL access all happen here, never
            // on the native watcher callback thread.
            if (_attribution.TryFind(raw, out var attribution, out var confidence, out var doubt))
            {
                change.ProcessID = attribution.ProcessID;
                change.ProcessName = attribution.ProcessName;
                change.Image = attribution.Image;
                change.Username = attribution.Username;
                change.UserSID = attribution.UserSID;
                change.AttributionStatus = attribution.Status;
                change.AttributionMethod = ProcessTracker.Method;
                change.AttributionConfidence = confidence;
                change.AttributionSourceTimestamp = attribution.SourceTimestamp;
                change.AttributionMissingReason = doubt;
            }

            if (change.AttributionStatus == AttributionStatus.Unattributed)
            {
                change.AttributionMethod = ProcessTracker.Method;
                change.AttributionConfidence = "None";
                change.AttributionMissingReason = "NoCorrelatedFileEvent";
            }

            // The normalization window already folds duplicate native notifications for one
            // logical operation. An admitted notification is integrity evidence even when its
            // final hash, size, and ACL match the latest-state projection.
            await _output.Add(change);
        }
    }
}
