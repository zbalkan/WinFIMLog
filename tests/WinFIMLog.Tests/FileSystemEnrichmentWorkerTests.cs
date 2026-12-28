using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.FIM;
using WinFIMLog.Health;
using WinFIMLog.Jobs;
using WinFIMLog.Utils;

namespace WinFIMLog.Tests;

[TestClass]
[OSCondition(OperatingSystems.Windows)]
public sealed class FileSystemEnrichmentWorkerTests
{
    [TestMethod]
    [Timeout(60_000)]
    public async Task A_notification_that_cannot_be_processed_is_a_coverage_gap()
    {
        var path = Path.Combine(Path.GetTempPath(), $"winfimlog-{Guid.NewGuid():N}.txt");
        var health = new GapRecorder();
        var settings = new Settings(SettingsAtomicPublicationTests.GenerationForTest("scope", Path.GetTempPath()));
        var queue = new FileSystemCaptureQueue(4, new HealthMetrics(), health);
        using var worker = new FileSystemEnrichmentWorker(queue, new FailingBuffer(), settings, health,
            NullLogger<FileSystemEnrichmentWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);

        queue.TryAdmit(new(Path.GetTempPath(), path, ChangeCategory.Created, Moment.Now));
        queue.CompleteWriter();
        await worker.ExecuteTask!;

        Assert.AreSequenceEqual([$"{path} NotificationFailed:IOException"], health.Gaps);
    }

    private sealed class FailingBuffer : IBuffer<FileSystemChange>
    {
        public Task Add(FileSystemChange change) => throw new IOException("fault injection");

        public int Count() => 0;

        public List<FileSystemChange> Peek(int count) => throw new NotSupportedException();

        public void Remove(int count) => throw new NotSupportedException();
    }

    private sealed class GapRecorder : IHealthReporter
    {
        internal ConcurrentQueue<string> Gaps { get; } = new();

        public void CoverageGap(string source, string scope, string reason, long lostCount = 1) => Gaps.Enqueue($"{scope} {reason}");

        public void SinkFailure(string sink, string reason, int attempt) => throw new NotSupportedException();

        public void SourceRecovered(string source, string scope, string action) => throw new NotSupportedException();
    }
}
