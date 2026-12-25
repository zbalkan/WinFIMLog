using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Events;
using WinFIMLog.FIM;
using WinFIMLog.Jobs;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class EventTimeTests
{
    private static readonly DateTimeOffset Changed = new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero).AddTicks(1234567);

    [TestMethod]
    [DataRow(0, "KernelEvent")]
    [DataRow(600, "KernelEvent", DisplayName = "a busy host")]
    [DataRow(-60, "Notification", DisplayName = "in the future")]
    [DataRow(86400, "Notification", DisplayName = "a day ago")]
    public void An_impossible_kernel_time_is_replaced_by_the_time_of_arrival(int delaySeconds, string expectedSource)
    {
        var received = Changed.AddSeconds(delaySeconds);

        var time = EventTime.Choose(Changed, received);

        Assert.AreEqual(expectedSource, time.Source);
        Assert.AreEqual(expectedSource == EventTime.Kernel ? Changed : received, time.Utc);
    }

    [TestMethod]
    [DataRow(10000, 10000, true, DisplayName = "the interval is over")]
    [DataRow(5000, 5000, false, DisplayName = "nothing happened")]
    [DataRow(11000, 11000, true, DisplayName = "drift is possible")]
    [DataRow(3605000, 5000, true, DisplayName = "the clock was set forward")]
    [DataRow(-3595000, 5000, true, DisplayName = "the clock was set back")]
    public void The_kernel_clock_is_related_again_after_a_while_and_after_a_clock_change(int clockMs, int elapsedMs, bool expected) =>
        Assert.AreEqual(expected, KernelEventClock.MustRelate(Changed.AddMilliseconds(clockMs), Changed, TimeSpan.FromMilliseconds(elapsedMs)));

    [TestMethod]
    public void A_finding_shows_when_the_change_happened_and_not_when_it_was_handled()
    {
        var file = FindingEventFactory.FileSystem(new FileSystemChange
        { ChangeCategory = ChangeCategory.Changed, Entity = "file", DateTime = Changed.ToOffset(TimeSpan.FromHours(3)) });
        var registry = FindingEventFactory.Registry(new RegistryChange
        { ChangeCategory = ChangeCategory.Changed, Entity = "key", DateTime = Changed, DateTimeSource = EventTime.Kernel });
        var baseline = FindingEventFactory.Baseline(new BaselineMetadata(), new ReconciliationResult { DetectedAt = Changed });

        foreach (var (record, source) in new[] { (file, "Notification"), (registry, "KernelEvent"), (baseline, "Detection") })
        {
            Assert.AreEqual(Changed, record.OccurredAt);
            Assert.AreEqual(TimeSpan.Zero, record.OccurredAt.Offset);
            Assert.AreEqual(source, record.Fields["OccurredAtSource"]);
        }
    }

    [TestMethod]
    public void The_outbox_keeps_the_full_time_and_completes_records_of_version_1()
    {
        var stored = new EventOutboxRecord
        {
            SchemaVersion = 1,
            EventId = 7777,
            RecordType = "FileSystemFinding",
            OccurredAt = Changed.AddTicks(-(Changed.Ticks % TimeSpan.TicksPerMillisecond)),
            OccurredAtUtcTicks = Changed.UtcTicks
        };

        var record = stored.ToEventContract();

        Assert.AreEqual(Changed, record.OccurredAt);
        Assert.AreEqual(EventContract.CurrentSchemaVersion, record.SchemaVersion);
        Assert.AreEqual(string.Empty, EventSchemas.Values(record)[^1]);
    }
}
