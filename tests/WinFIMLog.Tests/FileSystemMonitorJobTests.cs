using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.FIM;
using WinFIMLog.Health;
using WinFIMLog.Jobs;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class FileSystemMonitorJobTests
{
    [TestMethod]
    public async Task A_missing_folder_does_not_stop_the_others_and_is_monitored_when_it_appears()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-monitor-");
        // The missing folder comes first in the configuration.
        var missing = Path.Combine(root.FullName, "a missing folder");
        var existing = root.CreateSubdirectory("existing").FullName;
        var health = new RecordingHealth();
        var snapshots = new RecordingSnapshots();
        var settings = new Settings(new EffectiveSettings { ScopeHash = "scope", MonitoredPaths = [missing, existing] });
        var queue = new FileSystemCaptureQueue(settings, new HealthMetrics(), health);
        using var monitor = new FileSystemMonitorJob(NullLogger.Instance, queue, health, settings, snapshots, () => { });
        using var stop = new CancellationTokenSource();
        var running = monitor.RunAsync(stop.Token);
        try
        {
            await ExpectNotification(queue, Path.Combine(existing, "file.txt"));
            Assert.AreSequenceEqual([missing], health.Gaps);

            // The refresh of the configuration tries again. The same gap is reported only once.
            monitor.Reconfigure();
            Assert.HasCount(1, health.Gaps);
            Assert.IsEmpty(health.Recovered);

            Directory.CreateDirectory(missing);
            monitor.Reconfigure();
            await ExpectNotification(queue, Path.Combine(missing, "file.txt"));
            Assert.AreSequenceEqual([missing], health.Recovered);
            Assert.AreSequenceEqual([missing], snapshots.Requested);
        }
        finally
        {
            await stop.CancelAsync();
            await running;
            root.Delete(true);
        }
    }

    private static async Task ExpectNotification(FileSystemCaptureQueue queue, string path)
    {
        await File.WriteAllTextAsync(path, "content");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while ((await queue.ReadAsync(timeout.Token)).FullPath != path) { }
    }

    private sealed class RecordingHealth : IHealthReporter
    {
        public ConcurrentQueue<string> Gaps { get; } = new();

        public ConcurrentQueue<string> Recovered { get; } = new();

        public void CoverageGap(string source, string scope, string reason, long lostCount = 1) => Gaps.Enqueue(scope);

        public void SinkFailure(string sink, string reason, int attempt)
        { }

        public void SourceRecovered(string source, string scope, string action) => Recovered.Enqueue(scope);
    }

    private sealed class RecordingSnapshots : ISnapshotCoordinator
    {
        public ConcurrentQueue<string?> Requested { get; } = new();

        public void RequestFileSystemSnapshot(string reason, string? affectedScope = null) => Requested.Enqueue(affectedScope);

        public void RequestRegistrySnapshot(string reason, string? affectedScope = null)
        { }

        public void RequestScopeSnapshot(string reason)
        { }
    }
}
