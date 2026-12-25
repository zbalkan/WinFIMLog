using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using LiteDB;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Data;
using WinFIMLog.Events;
using WinFIMLog.FIM;
using WinFIMLog.Health;
using WinFIMLog.IO;
using WinFIMLog.Jobs;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class EventProviderTests
{
    private static readonly XNamespace Events = "http://schemas.microsoft.com/win/2004/08/events";

    private static XElement Provider => XDocument.Load(Path.Combine(AppContext.BaseDirectory, "WinFIMLog.man"))
        .Descendants(Events + "provider").Single();

    [TestMethod]
    public void Every_template_has_the_same_field_order_in_the_manifest_and_the_service()
    {
        var templates = Provider.Descendants(Events + "template").ToDictionary(
            element => (string)element.Attribute("tid")!,
            element => element.Elements(Events + "data").Select(data => (string)data.Attribute("name")!).ToArray());

        Assert.AreSequenceEqual(EventSchemas.RecordTypes.Order(), templates.Keys.Order());
        foreach (var (recordType, names) in templates)
        {
            Assert.IsTrue(EventSchemas.TryGetFields(recordType, out var fields));
            Assert.AreSequenceEqual(names, fields, recordType);
            Assert.AreEqual(EventSchemas.RecordIdField, fields[EventSchemas.RecordIdIndex], recordType);
        }
    }

    [TestMethod]
    public void Every_manifest_event_has_the_record_type_and_level_the_service_writes()
    {
        var levels = new Dictionary<EventLogEntryType, string>
        {
            [EventLogEntryType.Error] = "win:Error",
            [EventLogEntryType.Warning] = "win:Warning",
            [EventLogEntryType.Information] = "win:Informational"
        };
        var events = Provider.Descendants(Events + "event").ToList();
        foreach (var element in events)
        {
            var id = ushort.Parse((string)element.Attribute("value")!);
            EventIdCatalog.Validate(id, (string)element.Attribute("template")!);
            Assert.AreEqual(levels[EventIdCatalog.EntryType(id)], (string?)element.Attribute("level"), $"event {id}");
        }

        var ids = events.Select(element => ushort.Parse((string)element.Attribute("value")!));
        Assert.AreSequenceEqual(EventIdCatalog.EventIds.Order(), ids.Order());
    }

    [TestMethod]
    public void Every_producer_fills_its_whole_template()
    {
        var path = Path.Combine(Path.GetTempPath(), $"winfimlog-producers-{Guid.NewGuid():N}.db");
        try
        {
            using var context = new LiteDbContext(Options.Create(new LiteDbOptions { DatabasePath = path }));
            var sink = new CollectingSink();
            var settings = new Settings(SettingsAtomicPublicationTests.GenerationForTest("scope", Path.GetTempPath()));
            var health = new HealthReporter(NullLogger<HealthReporter>.Instance, settings, sink,
                new SnapshotHealthState(), new EventOutboxRepository(context));
            health.ConfigurationChanged("old", "new");
            health.CoverageGap("source", "scope", "reason");
            health.Heartbeat(new HealthMetrics());
            health.SinkFailure("sink", "reason", 1);
            health.SourceRecovered("source", "scope", "action");
            health.ClockChanged(new ClockChange("reason", default, default, new TimeZoneState("UTC", 0), new TimeZoneState("UTC", 0)));
            health.TpmIntegrityUnavailable("scope", "reason");
            sink.Write(FindingEventFactory.Registry(Change()));
            sink.Write(FindingEventFactory.FileSystem(new FileSystemChange
            { Id = "file", ScopeHash = "scope", ChangeCategory = ChangeCategory.Changed, Entity = "C:\\file" }));
            sink.Write(FindingEventFactory.Baseline(new BaselineMetadata(), new ReconciliationResult()));

            foreach (var record in sink.Records)
            {
                Assert.IsTrue(EventSchemas.TryGetFields(record.RecordType, out var fields));
                Assert.AreSequenceEqual(fields.Except(["OccurredAt", "RecordId", "ScopeHash"]).Order(),
                    record.Fields.Keys.Order(), record.RecordType);
            }

            // The audit record needs a real Security event and the service message has its own tests.
            Assert.AreSequenceEqual(EventSchemas.RecordTypes.Except(["SecurityAuditAttribution", "ServiceMessage"]).Order(),
                sink.Records.Select(record => record.RecordType).Order());
        }
        finally
        {
            File.Delete(path);
            File.Delete(Path.ChangeExtension(path, null) + "-log.db");
        }
    }

    [TestMethod]
    public void Field_without_a_place_in_the_template_is_refused_instead_of_dropped() =>
        Assert.Throws<ArgumentException>(() => EventSchemas.Values(EventContract.Create(7777, "FileSystemFinding",
            "old", "scope", new Dictionary<string, object?> { ["path"] = "C:\\evidence.txt" })));

    [TestMethod]
    public void Baseline_finding_uses_the_live_finding_vocabulary()
    {
        var record = FindingEventFactory.Baseline(new BaselineMetadata { Source = BaselineSource.Registry },
            new ReconciliationResult { Change = ReconciliationChange.Changed, NewPath = @"HKEY_LOCAL_MACHINE\SOFTWARE\Example" });

        Assert.AreEqual("Modified", record.Fields["Operation"]);
        Assert.AreEqual(@"HKLM\SOFTWARE\Example", record.Fields["CurrentPath"]);
        Assert.IsNull(record.Fields["PreviousPath"]);
    }

    [TestMethod]
    public void Manifest_identity_matches_the_provider_that_is_registered_by_the_service()
    {
        var provider = Provider;
        var channel = provider.Descendants(Events + "channel").Single();
        var events = provider.Descendants(Events + "event").ToList();

        Assert.AreEqual(WindowsEventProviderChannel.ProviderName, (string?)provider.Attribute("name"));
        Assert.AreEqual(WindowsEventProviderChannel.ProviderId, Guid.Parse((string)provider.Attribute("guid")!));
        Assert.AreEqual(WindowsEventProviderChannel.ChannelName, (string?)channel.Attribute("name"));
        Assert.IsTrue(events.All(element =>
            (string?)element.Attribute("version") == EventContract.CurrentSchemaVersion.ToString()));
    }

    [TestMethod]
    public void Missing_values_are_empty_and_control_characters_cannot_shift_fields()
    {
        var change = Change();
        change.ValueData = "visible\0hidden\nUsername: SYSTEM";
        change.Username = null;
        var channel = new RecordingChannel();

        new EventProviderSink(channel, TimeSpan.Zero).Write(FindingEventFactory.Registry(change));

        var values = Named(channel.Written.Single());
        Assert.AreEqual("visible\\u0000hidden\\u000AUsername: SYSTEM", values["Details"]);
        Assert.AreEqual(string.Empty, values["User"]);
        Assert.AreEqual(string.Empty, values["EvidenceMissingReason"]);
        Assert.AreEqual("42", values["ProcessId"]);
        Assert.IsFalse(channel.Written.Single().Any(value => value.Contains('\0')));
    }

    [TestMethod]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Example", @"HKLM\SOFTWARE\Example")]
    [DataRow(@"HKEY_USERS\S-1-5-18\Example", @"HKU\S-1-5-18\Example")]
    [DataRow("HKEY_USERS", "HKU")]
    [DataRow(@"HKEY_USERSX\Example", @"HKEY_USERSX\Example")]
    public void Shared_field_names_carry_values_in_the_sysmon_form(string key, string expected)
    {
        var change = Change();
        change.Entity = key;

        var values = Named(EventSchemas.Values(FindingEventFactory.Registry(change)));

        Assert.AreEqual(expected, values["TargetObject"]);
        Assert.AreEqual("data", values["Details"]);
        Assert.AreEqual(@"C:\Windows\System32\reg.exe", values["Image"]);
        Assert.AreEqual(@"CONTOSO\alice", values["User"]);
    }

    [TestMethod]
    public void Largest_finding_fits_in_one_event()
    {
        const int windowsLimitBytes = 65536;
        const int headerReserveBytes = 1024;
        var huge = new string('x', 100_000);
        var change = Change();
        change.Entity = change.ValueName = change.ValueData = change.ACLs = change.PreviousACL =
            change.Image = change.Username = huge;

        var file = new FileSystemChange
        {
            Id = "file",
            ScopeHash = "scope",
            ChangeCategory = ChangeCategory.Changed,
            Entity = huge,
            OldPath = huge,
            NewPath = huge,
            ACLs = huge,
            PreviousACL = huge,
            Image = huge,
            Username = huge,
            CurrentHash = new string('a', 64),
            PreviousHash = new string('b', 64)
        };

        foreach (var record in new[] { FindingEventFactory.Registry(change), FindingEventFactory.FileSystem(file) })
        {
            var payloadBytes = EventSchemas.Values(record).Sum(value => (value.Length + 1) * sizeof(char));
            Assert.IsLessThanOrEqualTo(windowsLimitBytes - headerReserveBytes, payloadBytes, record.RecordType);
        }
    }

    [TestMethod]
    public void Record_is_delivered_only_after_it_is_found_in_the_log()
    {
        var path = Path.Combine(Path.GetTempPath(), $"winfimlog-provider-{Guid.NewGuid():N}.db");
        try
        {
            using var context = new LiteDbContext(Options.Create(new LiteDbOptions { DatabasePath = path }));
            var outbox = new EventOutboxRepository(context);
            var channel = new RecordingChannel { Discards = true };
            var publisher = new EventOutboxPublisher(outbox,
                new EventProviderSink(channel, TimeSpan.Zero),
                NullLogger<EventOutboxPublisher>.Instance);
            outbox.Enqueue(FindingEventFactory.Registry(Change()));

            Assert.IsTrue(publisher.PublishReady());

            var pending = context.EventOutbox.FindById(new BsonValue("registry"));
            Assert.IsNull(pending.DeliveredAt);
            Assert.AreEqual(1, pending.DeliveryAttempts);

            channel.Discards = false;
            pending.NextAttemptAt = DateTimeOffset.MinValue;
            context.EventOutbox.Update(pending);
            Assert.IsTrue(publisher.PublishReady());

            Assert.IsNotNull(context.EventOutbox.FindById(new BsonValue("registry")).DeliveredAt);
        }
        finally
        {
            File.Delete(path);
            File.Delete(Path.ChangeExtension(path, null) + "-log.db");
        }
    }

    [TestMethod]
    public void Record_is_found_behind_any_number_of_newer_events()
    {
        var channel = new RecordingChannel();
        var sink = new EventProviderSink(channel, TimeSpan.Zero);
        sink.Write(FindingEventFactory.Registry(Change()));
        for (var index = 0; index < 5_000; index++)
        {
            channel.Written.Add(["time", $"newer-{index}"]);
        }

        Assert.Contains("registry", sink.FindRecorded(["registry"], DateTimeOffset.UtcNow));
    }

    private static RegistryChange Change() => new()
    {
        Id = "registry",
        ScopeHash = "scope",
        ChangeCategory = ChangeCategory.Changed,
        Entity = @"HKEY_LOCAL_MACHINE\SOFTWARE\Example\Name",
        Hive = "LocalMachine",
        ValueName = "Name",
        ValueData = "data",
        ACLs = "acl",
        ProcessID = 42,
        ProcessName = "reg",
        Image = @"C:\Windows\System32\reg.exe",
        Username = @"CONTOSO\alice"
    };

    private static Dictionary<string, string> Named(IReadOnlyList<string> values)
    {
        Assert.IsTrue(EventSchemas.TryGetFields("RegistryFinding", out var fields));
        return fields.Zip(values).ToDictionary(pair => pair.First, pair => pair.Second);
    }

    /// <summary>Windows accepts every write, but stores nothing while <see cref="Discards"/> is set.</summary>
    private sealed class RecordingChannel : IEventProviderChannel
    {
        public bool Discards { get; set; }
        public List<IReadOnlyList<string>> Written { get; } = [];

        public IEnumerable<string> RecordIdsSince(DateTimeOffset time) =>
            Written.AsEnumerable().Reverse().Select(values => values[EventSchemas.RecordIdIndex]);

        public void Write(ushort eventId, byte version, byte level, IReadOnlyList<string> values)
        {
            if (!Discards)
            {
                Written.Add(values);
            }
        }
    }

    private sealed class CollectingSink : ILocalEventSink
    {
        public List<EventContract> Records { get; } = [];

        public void Write(EventContract record, bool error = false) => Records.Add(record);
    }
}
