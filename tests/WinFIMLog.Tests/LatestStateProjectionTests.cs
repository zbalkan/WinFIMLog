using System;
using System.IO;
using System.Linq;
using LiteDB;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Data;
using WinFIMLog.Events;
using WinFIMLog.FIM;
using WinFIMLog.Health;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class LatestStateProjectionTests
{
    [TestMethod]
    public async System.Threading.Tasks.Task Rename_replaces_the_old_path_projection_and_enters_the_outbox()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-rename-{Guid.NewGuid():N}.db");
        using var context = CreateContext(databasePath);
        try
        {
            Store(context, FileChange("old", "C:\\old.txt", DateTimeOffset.UtcNow.AddSeconds(-1), "same"));
            var fileBuffer = new ChangeBuffer<FileSystemChange>();
            var renamed = FileChange("rename", "C:\\new.txt", DateTimeOffset.UtcNow, "same");
            renamed.OldPath = "C:\\old.txt";
            renamed.NewPath = "C:\\new.txt";
            await fileBuffer.Add(renamed);
            var consumer = Consumer(fileBuffer, new ChangeBuffer<RegistryChange>(), context);

            Assert.IsTrue(consumer.ProcessChanges());

            Assert.IsFalse(context.FileStates.Exists(x => x.Entity == "C:\\old.txt"));
            Assert.IsTrue(context.FileStates.Exists(x => x.Entity == "C:\\new.txt"));
            var record = context.EventOutbox.FindById("rename");
            Assert.AreEqual((ushort)7777, record.EventId);
            Assert.AreEqual("RenamedOrMoved", record.Fields["Operation"]);
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [TestMethod]
    public async System.Threading.Tasks.Task Every_event_enters_outbox_but_projection_keeps_latest_entity_state()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-projection-{Guid.NewGuid():N}.db");
        using var context = CreateContext(databasePath);
        try
        {
            var fileBuffer = new ChangeBuffer<FileSystemChange>();
            var registryBuffer = new ChangeBuffer<RegistryChange>();
            await fileBuffer.Add(FileChange("first", "C:\\Evidence.txt", DateTimeOffset.UtcNow.AddSeconds(-1), "one"));
            await fileBuffer.Add(FileChange("second", "c:\\evidence.txt", DateTimeOffset.UtcNow.AddHours(-1), "two"));
            // The clock was set back between the two changes.
            var consumer = Consumer(fileBuffer, registryBuffer, context);

            Assert.IsTrue(consumer.ProcessChanges());

            Assert.AreEqual(1, context.FileStates.Count());
            Assert.AreEqual("two", context.FileStates.FindOne(x => x.Entity == "c:\\evidence.txt").Hash);
            Assert.AreEqual(2, context.EventOutbox.Count());
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [TestMethod]
    public async System.Threading.Tasks.Task A_backlog_is_processed_in_the_order_of_the_changes()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-order-{Guid.NewGuid():N}.db");
        using var context = CreateContext(databasePath);
        try
        {
            // More changes than one batch holds, so the two states of a file are in different batches.
            const int files = 600;
            var fileBuffer = new ChangeBuffer<FileSystemChange>();
            foreach (var state in new[] { "old", "new" })
            {
                for (var index = 0; index < files; index++)
                {
                    await fileBuffer.Add(FileChange($"{state}-{index}", $"C:\\{index}.txt", DateTimeOffset.UtcNow, state));
                }
            }

            var consumer = Consumer(fileBuffer, new ChangeBuffer<RegistryChange>(), context);
            while (consumer.ProcessChanges()) { }

            Assert.AreEqual(files, context.FileStates.Count());
            Assert.AreEqual(0, context.FileStates.Count(x => x.Hash == "old"),
                "The latest state of a file was replaced by an older one.");
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [TestMethod]
    public async System.Threading.Tasks.Task Projection_replaces_one_indexed_entity_without_changing_unrelated_rows()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-projection-{Guid.NewGuid():N}.db");
        try
        {
            using (var seed = CreateContext(databasePath))
            {
                Store(seed, FileChange("old", "C:\\Evidence.txt", DateTimeOffset.UtcNow.AddMinutes(-1), "old"));
                Store(seed, FileChange("other", "C:\\Other.txt", DateTimeOffset.UtcNow, "other"));
            }

            using var context = CreateContext(databasePath);
            var fileBuffer = new ChangeBuffer<FileSystemChange>();
            await fileBuffer.Add(FileChange("new", "c:\\evidence.txt", DateTimeOffset.UtcNow, "new"));
            var consumer = Consumer(fileBuffer, new ChangeBuffer<RegistryChange>(), context);

            Assert.IsTrue(consumer.ProcessChanges());
            Assert.AreEqual(2, context.FileStates.Count());
            Assert.IsTrue(context.FileStates.Exists(x => x.Hash == "other"));
            Assert.IsTrue(context.FileStates.Exists(x => x.Hash == "new"));
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [TestMethod]
    public async System.Threading.Tasks.Task Each_registry_event_shows_the_permissions_just_before_it()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-previous-{Guid.NewGuid():N}.db");
        using var context = CreateContext(databasePath);
        try
        {
            const string key = "HKEY_LOCAL_MACHINE\\Software\\Vendor";
            var stored = RegistryChange("stored", key, DateTimeOffset.UtcNow);
            stored.ACLs = "acl 0";
            Store(context, stored);
            var buffer = new ChangeBuffer<RegistryChange>();
            foreach (var acl in new[] { "acl 1", "acl 2" })
            {
                var change = RegistryChange(acl, key, DateTimeOffset.UtcNow);
                change.ACLs = acl;
                await buffer.Add(change);
            }

            Consumer(new ChangeBuffer<FileSystemChange>(), buffer, context).ProcessChanges();

            Assert.AreEqual("acl 0", context.EventOutbox.FindById("acl 1").Fields["PreviousAcl"]);
            Assert.AreEqual("acl 1", context.EventOutbox.FindById("acl 2").Fields["PreviousAcl"]);
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [TestMethod]
    public async System.Threading.Tasks.Task Each_file_event_shows_the_state_just_before_it()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-previous-{Guid.NewGuid():N}.db");
        using var context = CreateContext(databasePath);
        try
        {
            Store(context, FileChange("stored", "C:\\a.txt", DateTimeOffset.UtcNow, "hash 0"));
            var renamed = FileChange("renamed", "C:\\b.txt", DateTimeOffset.UtcNow, "hash 1");
            renamed.OldPath = "C:\\a.txt";
            var buffer = new ChangeBuffer<FileSystemChange>();
            await buffer.Add(FileChange("changed", "C:\\a.txt", DateTimeOffset.UtcNow, "hash 1"));
            await buffer.Add(renamed);
            await buffer.Add(FileChange("changed again", "C:\\b.txt", DateTimeOffset.UtcNow, "hash 2"));
            await buffer.Add(FileChange("new file", "C:\\a.txt", DateTimeOffset.UtcNow, "hash 3"));

            Consumer(buffer, new ChangeBuffer<RegistryChange>(), context).ProcessChanges();

            Assert.AreEqual("hash 0", context.EventOutbox.FindById("changed").Fields["PreviousHash"]);
            Assert.AreEqual("hash 1", context.EventOutbox.FindById("renamed").Fields["PreviousHash"]);
            Assert.AreEqual("hash 1", context.EventOutbox.FindById("changed again").Fields["PreviousHash"]);
            Assert.IsNull(context.EventOutbox.FindById("new file").Fields["PreviousHash"],
                "The old name belongs to a different file after the rename.");
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [TestMethod]
    public async System.Threading.Tasks.Task A_renamed_file_that_changes_again_leaves_no_state_under_its_old_name()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-previous-{Guid.NewGuid():N}.db");
        using var context = CreateContext(databasePath);
        try
        {
            Store(context, FileChange("stored", "C:\\a.txt", DateTimeOffset.UtcNow, "hash 0"));
            var renamed = FileChange("renamed", "C:\\b.txt", DateTimeOffset.UtcNow, "hash 0");
            renamed.OldPath = "C:\\a.txt";
            var buffer = new ChangeBuffer<FileSystemChange>();
            await buffer.Add(renamed);
            await buffer.Add(FileChange("changed", "C:\\b.txt", DateTimeOffset.UtcNow, "hash 1"));

            Consumer(buffer, new ChangeBuffer<RegistryChange>(), context).ProcessChanges();

            Assert.AreEqual("hash 1", context.FileStates.FindAll().Single().Hash);
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [TestMethod]
    [DataRow(-1, "hash 0", null)]
    [DataRow(1, null, "hash 0")]
    public async System.Threading.Tasks.Task A_change_from_the_journal_replaces_only_an_older_state(int storedMinutesLater,
        string? previousHash, string? storedHash)
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-journal-{Guid.NewGuid():N}.db");
        using var context = CreateContext(databasePath);
        try
        {
            var vanished = DateTimeOffset.UtcNow;
            Store(context, FileChange("stored", "C:\\a.txt", vanished.AddMinutes(storedMinutesLater), "hash 0"));
            var deleted = FileChange("deleted", "C:\\a.txt", vanished, string.Empty);
            deleted.ChangeCategory = ChangeCategory.Deleted;
            deleted.DateTimeSource = EventTime.Journal;
            var buffer = new ChangeBuffer<FileSystemChange>();
            await buffer.Add(deleted);

            Consumer(buffer, new ChangeBuffer<RegistryChange>(), context).ProcessChanges();

            Assert.AreEqual(previousHash, context.EventOutbox.FindById("deleted").Fields["PreviousHash"]);
            Assert.AreEqual(storedHash ?? string.Empty, context.FileStates.FindAll().Single().Hash ?? string.Empty);
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [TestMethod]
    public async System.Threading.Tasks.Task A_registry_value_whose_name_ends_with_a_space_can_change_again()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-space-{Guid.NewGuid():N}.db");
        using var context = CreateContext(databasePath);
        try
        {
            foreach (var id in new[] { "first", "second" })
            {
                var buffer = new ChangeBuffer<RegistryChange>();
                await buffer.Add(RegistryChange(id, @"HKEY_LOCAL_MACHINE\SOFTWARE\Test\Value ", DateTimeOffset.UtcNow));
                Consumer(new ChangeBuffer<FileSystemChange>(), buffer, context).ProcessChanges();
            }

            var stored = context.RegistryStates.FindAll().Single();
            Assert.AreEqual(@"HKEY_LOCAL_MACHINE\SOFTWARE\Test\Value ", stored.Entity);
            Assert.AreEqual(2, context.EventOutbox.Count());
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [TestMethod]
    [DataRow(16383, (int)'a', DisplayName = "longest value name")]
    [DataRow(400, 0x5B57, DisplayName = "three bytes per character")]
    [DataRow(1, 0xD800, DisplayName = "invalid Unicode")]
    public async System.Threading.Tasks.Task A_name_that_Windows_allows_does_not_hold_back_other_changes(int length, int character)
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-name-{Guid.NewGuid():N}.db");
        using var context = CreateContext(databasePath);
        try
        {
            var entity = @"HKEY_USERS\S-1-5-21-1\Software\Run\" + new string((char)character, length);
            var buffer = new ChangeBuffer<RegistryChange>();
            foreach (var (id, acl) in new[] { ("first", "acl 1"), ("second", "acl 2") })
            {
                var change = RegistryChange(id, entity, DateTimeOffset.UtcNow);
                change.ACLs = acl;
                await buffer.Add(change);
                await buffer.Add(RegistryChange(id + " other", @"HKEY_LOCAL_MACHINE\Software\Other", DateTimeOffset.UtcNow));
                Assert.IsTrue(Consumer(new ChangeBuffer<FileSystemChange>(), buffer, context).ProcessChanges());
            }

            Assert.AreEqual(4, context.EventOutbox.Count());
            var second = context.EventOutbox.FindById("second").ToEventContract();
            Assert.AreEqual("acl 1", second.Fields["PreviousAcl"], "The stored state of the item was not found again.");
            Assert.AreEqual(EventFieldFormatter.FormatValue(entity.Replace("HKEY_USERS", "HKU")), EventFieldFormatter.FormatValue(second.Fields["TargetObject"]));
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [TestMethod]
    public async System.Threading.Tasks.Task A_change_that_cannot_be_stored_is_reported_and_does_not_hold_back_others()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-reject-{Guid.NewGuid():N}.db");
        using var context = CreateContext(databasePath);
        try
        {
            var buffer = new ChangeBuffer<FileSystemChange>();
            await buffer.Add(FileChange("before", "C:\\before.txt", DateTimeOffset.UtcNow, "hash"));
            var rejected = FileChange("rejected", "C:\\rejected.txt", DateTimeOffset.UtcNow, "hash");
            // More than LiteDB accepts in one document.
            rejected.ACLs = new string('x', 17 * 1024 * 1024);
            await buffer.Add(rejected);
            await buffer.Add(FileChange("after", "C:\\after.txt", DateTimeOffset.UtcNow, "hash"));

            Assert.IsTrue(Consumer(buffer, new ChangeBuffer<RegistryChange>(), context, new QuietHealth()).ProcessChanges());

            Assert.AreEqual(0, buffer.Count());
            Assert.IsNotNull(context.EventOutbox.FindById("before"));
            Assert.IsNotNull(context.EventOutbox.FindById("after"));
            var gap = context.EventOutbox.FindOne(x => x.RecordType == "CoverageGap");
            Assert.AreEqual("C:\\rejected.txt", gap.Fields["Scope"]);
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [TestMethod]
    public async System.Threading.Tasks.Task Changes_wait_in_their_order_while_the_database_is_out_of_order()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-outage-{Guid.NewGuid():N}.db");
        using var context = CreateContext(databasePath);
        try
        {
            var buffer = new ChangeBuffer<FileSystemChange>();
            foreach (var id in new[] { "one", "two" })
            {
                await buffer.Add(FileChange(id, "C:\\a.txt", DateTimeOffset.UtcNow, id));
            }

            var broken = new EventOutboxTests.FailingCommitContext(context) { CommitsToFail = int.MaxValue };
            Assert.Throws<InvalidOperationException>(() =>
                Consumer(buffer, new ChangeBuffer<RegistryChange>(), broken, new QuietHealth()).ProcessChanges());

            CollectionAssert.AreEqual(new[] { "one", "two" }, buffer.Take(10).ConvertAll(x => x.Id));
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [TestMethod]
    public async System.Threading.Tasks.Task A_short_database_failure_does_not_count_as_a_refused_change()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-short-{Guid.NewGuid():N}.db");
        using var context = CreateContext(databasePath);
        try
        {
            var buffer = new ChangeBuffer<FileSystemChange>();
            await buffer.Add(FileChange("one", "C:\\a.txt", DateTimeOffset.UtcNow, "one"));
            // All attempts for the batch and the one for the single change.
            var broken = new EventOutboxTests.FailingCommitContext(context) { CommitsToFail = 4 };
            var consumer = Consumer(buffer, new ChangeBuffer<RegistryChange>(), broken, new QuietHealth());

            Assert.Throws<InvalidOperationException>(() => consumer.ProcessChanges());
            Assert.IsTrue(consumer.ProcessChanges());

            Assert.AreEqual("one", context.EventOutbox.FindAll().Single().Id);
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    private static BufferConsumer Consumer(ChangeBuffer<FileSystemChange> fileBuffer, ChangeBuffer<RegistryChange> registryBuffer,
        ILiteDbContext context, IHealthReporter? health = null) => new(NullLogger<JobOrchestrator>.Instance, fileBuffer, registryBuffer, context,
        new Settings(SettingsAtomicPublicationTests.GenerationForTest("scope", "C:\\")),
        health ?? new RecordingHealth(), new EventOutboxRepository(context));

    private static void Store(LiteDbContext context, Change change)
    {
        var states = new LatestStates(change is FileSystemChange ? context.FileStates : context.RegistryStates);
        states.Update(LatestState.Of(change));
        states.Save();
    }

    private static LiteDbContext CreateContext(string databasePath) =>
        new(Options.Create(new LiteDbOptions { DatabasePath = databasePath }));

    private static FileSystemChange FileChange(string id, string entity, DateTimeOffset when, string hash) => new()
    {
        Id = id,
        Entity = entity,
        FullPath = entity,
        DateTime = when,
        ScopeHash = "scope",
        ChangeCategory = ChangeCategory.Changed,
        CurrentHash = hash,
        PreviousHash = string.Empty,
        ACLs = string.Empty,
        SourceComputer = "test"
    };

    private static RegistryChange RegistryChange(string id, string entity, DateTimeOffset when) => new()
    {
        Id = id,
        Entity = entity,
        DateTime = when,
        ScopeHash = "scope",
        ConfigChangeType = ConfigChangeType.Registry,
        ChangeCategory = ChangeCategory.Changed,
        ACLs = string.Empty,
        Hive = "LocalMachine",
        KeyName = entity,
        SourceComputer = "test"
    };

    private static void DeleteDatabase(string databasePath)
    {
        if (File.Exists(databasePath)) File.Delete(databasePath);
        if (File.Exists(databasePath + "-log")) File.Delete(databasePath + "-log");
    }

    private sealed class RecordingHealth : IHealthReporter
    {
        public void CoverageGap(string source, string scope, string reason, long lostCount = 1)
        { }

        public void SinkFailure(string sink, string reason, int attempt) => Assert.Fail($"Unexpected sink failure: {sink}/{reason}");

        public void SourceRecovered(string source, string scope, string action)
        { }
    }

    private sealed class QuietHealth : IHealthReporter
    {
        public void CoverageGap(string source, string scope, string reason, long lostCount = 1)
        { }

        public void SinkFailure(string sink, string reason, int attempt)
        { }

        public void SourceRecovered(string source, string scope, string action)
        { }
    }
}
