using System;
using System.Collections.Generic;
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
using WinFIMLog.IO;
using WinFIMLog.Jobs;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class EventProviderTests
{
    private static readonly XNamespace Events = "http://schemas.microsoft.com/win/2004/08/events";

    private static XElement Provider => XDocument.Load(Path.Combine(AppContext.BaseDirectory, "WinFIMLog.man"))
        .Descendants(Events + "provider").Single();

    [TestMethod]
    public void Registry_fields_match_the_manifest_template_and_the_finding()
    {
        Assert.IsTrue(EventSchemas.TryGetFields("RegistryFinding", out var fields));
        var template = Provider.Descendants(Events + "template")
            .Single(element => (string?)element.Attribute("tid") == "RegistryFinding")
            .Elements(Events + "data").Select(element => (string)element.Attribute("name")!);

        Assert.AreSequenceEqual(template, fields);
        Assert.AreEqual(EventSchemas.RecordIdField, fields[EventSchemas.RecordIdIndex]);
        Assert.AreSequenceEqual(FindingEventFactory.Registry(Change()).Fields.Keys.Order(),
            fields.Except(["OccurredAt", "RecordId", "ScopeHash"]).Order());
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
        Assert.AreSequenceEqual(["7786", "7787", "7788"], events.Select(element => (string)element.Attribute("value")!));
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
    public void Largest_registry_finding_fits_in_one_event()
    {
        const int windowsLimitBytes = 65536;
        const int headerReserveBytes = 1024;
        var huge = new string('x', 100_000);
        var change = Change();
        change.Entity = change.ValueName = change.ValueData = change.ACLs = change.PreviousACL =
            change.Image = change.Username = huge;

        var payloadBytes = EventSchemas.Values(FindingEventFactory.Registry(change))
            .Sum(value => (value.Length + 1) * sizeof(char));

        Assert.IsLessThanOrEqualTo(windowsLimitBytes - headerReserveBytes, payloadBytes);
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
            var classic = new CountingWriter();
            var publisher = new EventOutboxPublisher(outbox,
                new EventRecordRouter(new EventProviderSink(channel, TimeSpan.Zero), classic),
                NullLogger<EventOutboxPublisher>.Instance);
            outbox.Enqueue(FindingEventFactory.Registry(Change()));
            outbox.Enqueue(EventContract.Create(7777, "FileSystemFinding", "file", "scope",
                new Dictionary<string, object?> { ["path"] = "C:\\evidence.txt" }));

            Assert.IsTrue(publisher.PublishReady());

            var pending = context.EventOutbox.FindById(new BsonValue("registry"));
            Assert.IsNull(pending.DeliveredAt);
            Assert.AreEqual(1, pending.DeliveryAttempts);
            Assert.IsNotNull(context.EventOutbox.FindById(new BsonValue("file")).DeliveredAt);
            Assert.AreEqual(1, classic.Count);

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

        public IEnumerable<string> NewestRecordIds() =>
            Written.AsEnumerable().Reverse().Select(values => values[EventSchemas.RecordIdIndex]);

        public void Write(ushort eventId, byte version, byte level, IReadOnlyList<string> values)
        {
            if (!Discards)
            {
                Written.Add(values);
            }
        }
    }

    private sealed class CountingWriter : IEventRecordWriter
    {
        public int Count { get; private set; }

        public void Write(EventContract record, bool error = false) => Count++;
    }
}
