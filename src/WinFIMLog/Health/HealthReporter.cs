using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Extensions.Logging;
using WinFIMLog.Events;
using WinFIMLog.IO;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Health
{
    internal sealed class HealthReporter(ILogger<HealthReporter> logger, Settings settings,
        ILocalEventSink eventSink, SnapshotHealthState snapshots, EventOutboxRepository outbox) : IHealthReporter
    {
        public void ClockChanged(ClockChange change) =>
            Write(HealthEventId.ClockChanged, "ClockChanged", new Dictionary<string, object?>
            {
                ["Reason"] = change.Reason,
                ["PreviousTime"] = Text(change.PreviousTime),
                ["CurrentTime"] = Text(change.CurrentTime),
                ["DifferenceMs"] = (long)(change.CurrentTime - change.PreviousTime).TotalMilliseconds,
                ["PreviousTimeZone"] = change.PreviousZone.Name,
                ["CurrentTimeZone"] = change.CurrentZone.Name,
                ["PreviousUtcOffsetMinutes"] = change.PreviousZone.UtcOffsetMinutes,
                ["CurrentUtcOffsetMinutes"] = change.CurrentZone.UtcOffsetMinutes
            },
                // Every start finds the same newest event. The outbox takes a record ID only once.
                recordId: change.Reason == ClockChange.BehindRecords ? $"clock-behind-{change.PreviousTime.UtcTicks}" : null);

        public void ConfigurationChanged(string previousScopeHash, string newScopeHash) =>
            Write(HealthEventId.ConfigurationChanged, "ConfigurationChanged", new Dictionary<string, object?>
            { ["PreviousScopeHash"] = previousScopeHash, ["CurrentScopeHash"] = newScopeHash });

        public void CoverageGap(string source, string scope, string reason, long lostCount = 1) =>
                    Write(HealthEventId.CoverageGap, "CoverageGap", new Dictionary<string, object?>
                    { ["Source"] = source, ["Scope"] = scope, ["Reason"] = reason, ["LostCount"] = lostCount }, true);

        public void Heartbeat(HealthMetrics metrics) =>
            Write(HealthEventId.Heartbeat, "Health", new Dictionary<string, object?>
            {
                ["QueueDepth"] = metrics.QueueDepth,
                ["OldestItemAgeMs"] = metrics.OldestItemAge.TotalMilliseconds,
                ["Accepted"] = metrics.Accepted,
                ["Processed"] = metrics.Processed,
                ["Dropped"] = metrics.Dropped,
                ["EnrichmentFailures"] = metrics.EnrichmentFailures,
                ["FileSystemSnapshotRunning"] = snapshots.FileSystemRunning,
                ["FileSystemSnapshotFailures"] = snapshots.FileSystemFailures,
                ["FileSystemSnapshotLastSuccess"] = Text(snapshots.FileSystemLastSuccess),
                ["FileSystemSnapshotLastDurationMs"] = snapshots.FileSystemLastDuration.TotalMilliseconds,
                ["RegistrySnapshotRunning"] = snapshots.RegistryRunning,
                ["RegistrySnapshotFailures"] = snapshots.RegistryFailures,
                ["RegistrySnapshotLastSuccess"] = Text(snapshots.RegistryLastSuccess),
                ["RegistrySnapshotLastDurationMs"] = snapshots.RegistryLastDuration.TotalMilliseconds,
                ["EventOutboxPending"] = outbox.PendingCount,
                ["EventOutboxOldestAgeMs"] = outbox.OldestPending is { } oldest
                    // This age spans restarts, so only the system clock can tell it.
                    ? Math.Max(0, (DateTimeOffset.UtcNow - oldest).TotalMilliseconds) : 0,
                ["DatabaseBytes"] = DatabaseBytes(),
                ["DatabaseVolumeFreeBytes"] = DatabaseVolumeFreeBytes()
            });

        public void SinkFailure(string sink, string reason, int attempt) =>
            Write(HealthEventId.SinkFailure, "SinkFailure", new Dictionary<string, object?>
            { ["Sink"] = sink, ["Reason"] = reason, ["Attempt"] = attempt }, true);

        public void TpmIntegrityUnavailable(string scope, string reason,
            BaselineAlgorithm fallbackAlgorithm = BaselineAlgorithm.Sha256) =>
            Write(HealthEventId.TpmIntegrityUnavailable, "TpmIntegrityUnavailable", new Dictionary<string, object?>
            { ["Scope"] = scope, ["Reason"] = reason, ["FallbackAlgorithm"] = (int)fallbackAlgorithm }, true);

        public void SourceRecovered(string source, string scope, string action) =>
                            Write(HealthEventId.SourceRecovered, "SourceRecovered", new Dictionary<string, object?>
                            { ["Source"] = source, ["Scope"] = scope, ["Action"] = action });

        private long? DatabaseBytes()
        { try { return new FileInfo(settings.DatabasePath).Exists ? new FileInfo(settings.DatabasePath).Length : 0; } catch { return null; } }

        private long? DatabaseVolumeFreeBytes()
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(settings.DatabasePath));
                return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
            }
            catch { return null; }
        }

        // The database would cut a time to milliseconds, so the outbox gets the final text.
        private static string? Text(DateTimeOffset? time) => time is null ? null : EventFieldFormatter.FormatValue(time);

        private void Write(HealthEventId id, string type, IReadOnlyDictionary<string, object?> fields, bool error = false,
            string? recordId = null)
        {
            var record = EventContract.Create((ushort)id, type, recordId ?? Guid.NewGuid().ToString("N"), settings.ScopeHash, fields);
            try { eventSink.Write(record, error); }
            catch (Exception exception)
            {
                // The reporting sink itself may be the failed component. Never recurse through
                // SinkFailure; log it as a service message instead.
                logger.LogError(exception, "Structured health record {RecordType} ({EventId}) could not be written", type, (ushort)id);
            }
        }
    }
}
