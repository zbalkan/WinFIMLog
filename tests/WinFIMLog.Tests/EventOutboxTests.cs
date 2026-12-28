using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LiteDB;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Data;
using WinFIMLog.Events;
using WinFIMLog.Health;
using WinFIMLog.IO;
using WinFIMLog.Jobs;
using WinFIMLog.Snapshots;
using WinFIMLog.Utils;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class EventOutboxTests
{
    private LiteDbContext context = null!;
    private string databasePath = null!;
    private EventOutboxRepository outbox = null!;

    [TestCleanup]
    public void Cleanup()
    {
        context.Dispose();
        if (File.Exists(databasePath))
        {
            File.Delete(databasePath);
        }

        if (File.Exists(databasePath + "-log"))
        {
            File.Delete(databasePath + "-log");
        }
    }

    [TestMethod]
    public void Empty_record_type_is_discarded_instead_of_retried_forever()
    {
        context.EventOutbox.Insert(new EventOutboxRecord
        {
            Id = "empty",
            RecordType = string.Empty,
            CreatedAt = DateTimeOffset.UtcNow,
            NextAttemptAt = DateTimeOffset.MinValue
        });
        var logger = new RecordingLogger<EventOutboxPublisher>();
        var publisher = new EventOutboxPublisher(outbox, new FailOnceWriter(), logger);

        Assert.IsTrue(publisher.PublishReady());

        Assert.AreEqual(0L, outbox.PendingCount);
        Assert.AreSequenceEqual([LogLevel.Warning], logger.Levels);
        Assert.IsFalse(publisher.PublishReady());
    }

    [TestMethod]
    public void Failed_delivery_replays_the_same_stable_record_id()
    {
        outbox.Enqueue(Record("stable"));
        var writer = new FailOnceWriter();
        var publisher = new EventOutboxPublisher(outbox, writer, NullLogger<EventOutboxPublisher>.Instance);

        Assert.IsTrue(publisher.PublishReady());
        var pending = context.EventOutbox.FindById(new BsonValue("stable"));
        Assert.AreEqual(1, pending.DeliveryAttempts);
        pending.NextAttemptAt = DateTimeOffset.MinValue;
        context.EventOutbox.Update(pending);

        Assert.IsTrue(publisher.PublishReady());
        Assert.AreEqual(0L, outbox.PendingCount);
        Assert.AreSequenceEqual(["stable", "stable"], writer.RecordIds);
    }

    [TestMethod]
    public void Uncommitted_acknowledgement_keeps_the_records_pending_and_the_publisher_running()
    {
        var failing = new FailingCommitContext(context);
        var failingOutbox = new EventOutboxRepository(failing);
        failingOutbox.Enqueue(Record("first"));
        failingOutbox.Enqueue(Record("second"));
        failing.CommitsToFail = 1;
        var publisher = new EventOutboxPublisher(failingOutbox, new AcceptingWriter(), NullLogger<EventOutboxPublisher>.Instance);

        var before = DateTimeOffset.UtcNow;
        Assert.IsTrue(publisher.PublishReady());

        var records = context.EventOutbox.FindAll().ToList();
        Assert.HasCount(2, records);
        foreach (var record in records)
        {
            Assert.AreEqual(1, record.DeliveryAttempts);
            Assert.AreEqual(nameof(InvalidOperationException), record.LastError);
            Assert.IsTrue(record.NextAttemptAt > before.AddMilliseconds(900));
        }
    }

    [TestMethod]
    public void Delivered_events_are_confirmed_in_one_transaction()
    {
        // A transaction for each event limited the delivery to about 40 events per second.
        var counting = new FailingCommitContext(context);
        var countingOutbox = new EventOutboxRepository(counting);
        countingOutbox.EnqueueBatch(() => Enumerable.Range(0, 100).Select(number => (Record($"event {number}"), false)));
        counting.Transactions = 0;

        Assert.IsTrue(new EventOutboxPublisher(countingOutbox, new AcceptingWriter(), NullLogger<EventOutboxPublisher>.Instance).PublishReady());

        Assert.AreEqual(0, countingOutbox.PendingCount);
        Assert.AreEqual(1, counting.Transactions);
    }

    [TestInitialize]
    public void Initialise()
    {
        databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-outbox-{Guid.NewGuid():N}.db");
        context = new LiteDbContext(Options.Create(new LiteDbOptions { DatabasePath = databasePath }));
        outbox = new EventOutboxRepository(context);
    }

    [TestMethod]
    public async Task Live_outbox_admission_progresses_during_chunked_baseline_staging()
    {
        var repository = new BaselineRepository(context);
        var baseline = repository.Begin(BaselineSource.FileSystem, "scope", "volume");
        var members = Enumerable.Range(0, 2_000).Select(index => new BaselineMember
        {
            Identity = $"C:\\scope\\{index}",
            Path = $"C:\\scope\\{index}",
            NodeType = SnapshotNodeType.File,
            HashState = HashEvidenceState.Hashed,
            ContentHash = index.ToString(),
            AclState = EvidenceAvailability.Available
        }).ToArray();

        var baselineTask = Task.Run(() => repository.ReconcileAndComplete(baseline, members));
        var liveTask = Task.Run(() => Parallel.For(0, 100,
            index => outbox.Enqueue(Record($"live-{index}"))));
        await Task.WhenAll(baselineTask, liveTask);

        Assert.AreEqual(BaselineStatus.Complete, baseline.Status);
        Assert.AreEqual(100, context.EventOutbox.Count());
        Assert.AreEqual(2_000, context.BaselineMembers.Count());
    }

    [TestMethod]
    public void Outbox_persists_native_contract_fields_in_LiteDB()
    {
        outbox.Enqueue(Record("native"));

        var stored = context.EventOutbox.FindById(new BsonValue("native"));
        Assert.AreEqual(EventContract.CurrentSchemaVersion, stored.SchemaVersion);
        Assert.AreEqual((ushort)7777, stored.EventId);
        Assert.AreEqual("FileSystemFinding", stored.RecordType);
        Assert.AreEqual("scope", stored.ScopeHash);
        Assert.AreEqual("C:\\evidence.txt", stored.Fields["TargetFilename"]);
    }

    [TestMethod]
    public void Outbox_keeps_acl_evidence_as_key_value_text_when_delivered()
    {
        const string acl = "Owner: BUILTIN\\Administrators; PrimaryGroup: None; AceCount: 0";
        var record = EventContract.Create(7777, "FileSystemFinding", "acl", "scope",
            new Dictionary<string, object?> { ["PreviousAcl"] = acl });
        outbox.Enqueue(record);

        var stored = context.EventOutbox.FindById(new BsonValue("acl"));
        Assert.IsInstanceOfType<string>(stored.Fields["PreviousAcl"]);

        Assert.Contains(acl, EventSchemas.Values(stored.ToEventContract()));
    }

    [TestMethod]
    public void Outbox_records_have_the_constructor_required_by_LiteDB()
    {
        var constructor = typeof(EventOutboxRecord).GetConstructor(Type.EmptyTypes);

        Assert.IsNotNull(constructor);
        Assert.IsTrue(constructor.IsPublic);
    }

    [TestMethod]
    public void Projection_and_outbox_are_committed_atomically()
    {
        Assert.Throws<InvalidOperationException>(() => outbox.EnqueueBatch(Records));

        Assert.AreEqual(0, context.FileStates.Count());
        Assert.AreEqual(0, context.EventOutbox.Count());

        IEnumerable<(EventContract Record, bool Error)> Records()
        {
            context.FileStates.Insert(LatestState.Of(new FIM.FileSystemChange { Entity = "C:\\one" }));
            yield return (Record("atomic"), false);
            throw new InvalidOperationException("fault injection");
        }
    }

    [TestMethod]
    public void A_clock_that_is_set_back_does_not_hold_back_a_retry()
    {
        outbox.Enqueue(Record("waiting"));
        outbox.Failed(context.EventOutbox.FindById(new BsonValue("waiting")), new IOException());

        Assert.HasCount(0, outbox.Ready(DateTimeOffset.UtcNow));
        Assert.HasCount(1, outbox.Ready(DateTimeOffset.UtcNow.AddDays(-1)));
    }

    [TestMethod]
    public void A_backlog_does_not_wait_for_the_event_log_after_every_few_events()
    {
        outbox.EnqueueBatch(() => Enumerable.Range(0, 1000).Select(index => (Record($"{index}"), false)));
        var writer = new CountingWriter();

        Assert.IsTrue(new EventOutboxPublisher(outbox, writer, NullLogger<EventOutboxPublisher>.Instance).PublishReady());

        Assert.AreEqual(0L, outbox.PendingCount);
        Assert.AreEqual(1, writer.Confirmations);
    }

    [TestMethod]
    public void Large_events_are_published_in_smaller_batches()
    {
        outbox.EnqueueBatch(() => Enumerable.Range(0, 30).Select(index => (Record($"{index}"), false)));
        var writer = new CountingWriter { BytesPerEvent = 1024 * 1024 };
        var publisher = new EventOutboxPublisher(outbox, writer, NullLogger<EventOutboxPublisher>.Instance);

        while (publisher.PublishReady())
        { }

        Assert.AreEqual(0L, outbox.PendingCount);
        Assert.AreEqual(3, writer.Confirmations);
    }

    [TestMethod]
    public void A_delivered_event_leaves_only_its_time()
    {
        outbox.Enqueue(Record("event"));
        var created = outbox.Newest;

        Assert.IsTrue(new EventOutboxPublisher(outbox, new AcceptingWriter(), NullLogger<EventOutboxPublisher>.Instance).PublishReady());

        Assert.AreEqual(0, context.EventOutbox.Count());
        Assert.IsNotNull(created);
        // The check of the clock at the next start needs it.
        Assert.AreEqual(created, outbox.Newest);
    }

    [TestMethod]
    public void The_newest_time_is_kept_after_the_clock_was_set_back()
    {
        var beforeTheClockWasSetBack = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds());
        context.EventOutbox.Insert(new EventOutboxRecord { Id = "ahead", RecordType = "Finding", CreatedAt = beforeTheClockWasSetBack });
        outbox.Delivered(context.EventOutbox.FindAll().ToList());
        outbox.Enqueue(Record("later"));

        Assert.AreEqual(beforeTheClockWasSetBack, outbox.Newest);
        outbox.Delivered(context.EventOutbox.FindAll().ToList());

        Assert.AreEqual(beforeTheClockWasSetBack, outbox.Newest);
    }

    [TestMethod]
    public void A_clock_that_was_set_back_is_reported_by_one_start_only()
    {
        var zone = new TimeZoneState("UTC", 0);
        var now = Moment.Now;
        context.EventOutbox.Insert(new EventOutboxRecord { Id = "ahead", RecordType = "Finding", CreatedAt = now.Utc.AddHours(1) });
        outbox.Delivered(context.EventOutbox.FindAll().ToList());
        var health = new ClockRecorder();

        new ClockMonitor(health, outbox, NullLogger<ClockMonitor>.Instance).CompareWithRecords(now, zone);
        new ClockMonitor(health, outbox, NullLogger<ClockMonitor>.Instance).CompareWithRecords(now, zone);
        Assert.HasCount(1, health.Changes);

        // Newer events and another change of the clock.
        context.EventOutbox.Insert(new EventOutboxRecord { Id = "further", RecordType = "Finding", CreatedAt = now.Utc.AddHours(2) });
        new ClockMonitor(health, outbox, NullLogger<ClockMonitor>.Instance).CompareWithRecords(now, zone);
        Assert.HasCount(2, health.Changes);
    }

    [TestMethod]
    public void Delivery_leaves_the_events_that_still_wait()
    {
        outbox.Enqueue(Record("waiting"));
        outbox.Failed(context.EventOutbox.FindById(new BsonValue("waiting")), new IOException());
        outbox.Enqueue(Record("ready"));

        Assert.IsTrue(new EventOutboxPublisher(outbox, new AcceptingWriter(), NullLogger<EventOutboxPublisher>.Instance).PublishReady());

        Assert.AreEqual("waiting", context.EventOutbox.FindAll().Single().Id);
    }

    [TestMethod]
    public void Reading_a_batch_does_not_take_longer_with_a_larger_backlog()
    {
        outbox.EnqueueBatch(() => Enumerable.Range(0, 100).Select(index => (Record($"first {index}"), false)));
        var small = AllocatedByReady();
        outbox.EnqueueBatch(() => Enumerable.Range(0, 5000).Select(index => (Record($"later {index}"), false)));

        // Reading all waiting events for each batch took more than a second with 150,000 of them.
        Assert.IsLessThan(3 * small, AllocatedByReady());

        // The allocated memory shows the amount of work and, unlike the time, is the same on each run.
        long AllocatedByReady()
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.HasCount(10, outbox.Ready(DateTimeOffset.UtcNow, 10));
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    private static EventContract Record(string id) => EventContract.Create(7777, "FileSystemFinding", id,
        "scope", new Dictionary<string, object?> { ["TargetFilename"] = "C:\\evidence.txt" });

    private sealed class CountingWriter : IEventRecordWriter
    {
        internal int BytesPerEvent { get; init; }

        internal int Confirmations { get; private set; }

        public IReadOnlySet<string> FindRecorded(IReadOnlyCollection<string> recordIds, DateTimeOffset writtenSince)
        {
            Confirmations++;
            return recordIds.ToHashSet();
        }

        public int Write(EventContract record, bool error = false) => BytesPerEvent;
    }

    private sealed class AcceptingWriter : IEventRecordWriter
    {
        public IReadOnlySet<string> FindRecorded(IReadOnlyCollection<string> recordIds, DateTimeOffset writtenSince) => recordIds.ToHashSet();

        public int Write(EventContract record, bool error = false) => 0;
    }

    internal sealed class FailingCommitContext(ILiteDbContext inner) : ILiteDbContext
    {
        public ILiteCollection<BaselineMember> BaselineMembers => inner.BaselineMembers;
        public ILiteCollection<BaselineMetadata> Baselines => inner.Baselines;
        public int CommitsToFail { get; set; }
        public int CommitsToSucceed { get; set; }
        public ILiteCollection<JournalPosition> JournalPositions => inner.JournalPositions;
        public ILiteCollection<EventOutboxRecord> EventOutbox => inner.EventOutbox;
        public ILiteCollection<OutboxTimes> OutboxTimes => inner.OutboxTimes;
        public ILiteCollection<LatestState> FileStates => inner.FileStates;
        public ILiteCollection<LatestState> RegistryStates => inner.RegistryStates;

        public void Dispose()
        { }

        public int Transactions { get; set; }

        public bool ExecuteTransaction(Action action)
        {
            Transactions++;
            if (CommitsToSucceed > 0)
            {
                CommitsToSucceed--;
                return inner.ExecuteTransaction(action);
            }

            return CommitsToFail-- <= 0 && inner.ExecuteTransaction(action);
        }
    }

    private sealed class FailOnceWriter : IEventRecordWriter
    {
        private bool fail = true;
        public List<string> RecordIds { get; } = [];

        public int Write(EventContract record, bool error = false)
        {
            RecordIds.Add(record.RecordId);
            if (fail) { fail = false; throw new IOException("fault injection"); }
            return 0;
        }

        public IReadOnlySet<string> FindRecorded(IReadOnlyCollection<string> recordIds, DateTimeOffset writtenSince) => recordIds.ToHashSet();
    }

    private sealed class ClockRecorder : IHealthReporter
    {
        internal List<ClockChange> Changes { get; } = [];

        public void ClockChanged(ClockChange change) => Changes.Add(change);

        public void CoverageGap(string source, string scope, string reason, long lostCount = 1) => throw new NotSupportedException();

        public void SinkFailure(string sink, string reason, int attempt) => throw new NotSupportedException();

        public void SourceRecovered(string source, string scope, string action) => throw new NotSupportedException();
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<LogLevel> Levels { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Levels.Add(logLevel);
    }
}
