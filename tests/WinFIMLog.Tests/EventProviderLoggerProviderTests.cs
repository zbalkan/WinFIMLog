using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Events;
using WinFIMLog.IO;
using WinFIMLog.Utils;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class EventProviderLoggerProviderTests
{
    [TestMethod]
    [DataRow(LogLevel.Critical, 7770)]
    [DataRow(LogLevel.Error, 7770)]
    [DataRow(LogLevel.Warning, 7771)]
    [DataRow(LogLevel.Information, 7780)]
    public void Level_alone_selects_the_event_so_other_libraries_cannot_claim_a_finding_id(LogLevel level, int expected)
    {
        var writer = new Writer();

        Logger(writer).Log(level, new EventId(7791), "message");

        Assert.AreEqual(expected, writer.Records.Single().EventId);
        Assert.HasCount(5, EventSchemas.Values(writer.Records.Single()));
    }

    [TestMethod]
    public void Exception_and_component_are_separate_fields()
    {
        var writer = new Writer();

        Logger(writer).LogError(new IOException("disk"), "Could not read {Path}", "C:\\file");

        var record = writer.Records.Single();
        Assert.AreEqual("component", record.Fields["Component"]);
        Assert.AreEqual("Could not read C:\\file", record.Fields["Message"]);
        Assert.Contains("disk", (string)record.Fields["Exception"]!);
    }

    [TestMethod]
    public void Cancellation_is_information_even_when_logged_as_an_error()
    {
        var writer = new Writer();

        Logger(writer).LogError(new TaskCanceledException("stopped"), "Stopping");

        Assert.AreEqual(7780, writer.Records.Single().EventId);
    }

    [TestMethod]
    public void Unavailable_channel_never_throws_and_reports_the_first_problem_once()
    {
        var fallback = new List<(string Message, EventLogEntryType Type)>();
        var logger = Logger(new Writer { Fails = true }, (message, type) => fallback.Add((message, type)));

        logger.LogInformation("not worth reporting");
        logger.LogWarning("first");
        logger.LogError("second");

        Assert.HasCount(1, fallback);
        Assert.AreEqual(EventLogEntryType.Warning, fallback[0].Type);
        Assert.Contains("first", fallback[0].Message);
    }

    [TestMethod]
    public void Failure_of_both_logs_does_not_reach_the_caller() =>
        Logger(new Writer { Fails = true }, (_, _) => throw new InvalidOperationException()).LogError("message");

    private static ILogger Logger(Writer writer, Action<string, EventLogEntryType>? fallback = null) =>
        new EventProviderLoggerProvider(writer, fallback ?? ((_, _) => Assert.Fail("Unexpected fallback."))).CreateLogger("component");

    private sealed class Writer : IEventRecordWriter
    {
        public bool Fails { get; init; }
        public List<EventContract> Records { get; } = [];

        public IReadOnlySet<string> FindRecorded(IReadOnlyCollection<string> recordIds, DateTimeOffset writtenSince) => throw new NotSupportedException();

        public int Write(EventContract record, bool error = false)
        {
            if (Fails)
            {
                throw new IOException("channel disabled");
            }

            Records.Add(record);
            return 0;
        }
    }
}
