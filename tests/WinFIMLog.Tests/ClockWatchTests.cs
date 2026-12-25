using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Health;
using WinFIMLog.Jobs;
using WinFIMLog.Utils;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class ClockWatchTests
{
    private static readonly TimeZoneState Winter = new("FLE Standard Time", 120);
    private static readonly TimeZoneState Summer = new("FLE Standard Time", 180);
    private static readonly Moment Start = new(new DateTimeOffset(2026, 3, 29, 0, 59, 0, TimeSpan.Zero), TimeSpan.FromHours(1));
    private readonly ClockWatch watch = new(Start, Winter);

    [TestMethod]
    [DataRow(1, DisplayName = "next second")]
    [DataRow(28800, DisplayName = "a night of sleep")]
    public void Passing_time_is_not_a_clock_change(int seconds) =>
        Assert.IsEmpty(watch.Observe(After(seconds), Winter));

    [TestMethod]
    [DataRow(3600)]
    [DataRow(-3600)]
    [DataRow(-2)]
    public void A_clock_that_was_set_is_reported_once_with_both_times(int jump)
    {
        var change = watch.Observe(After(1, jump), Winter).Single();

        Assert.AreEqual("ClockSet", change.Reason);
        Assert.AreEqual(Start.Utc.AddSeconds(1), change.PreviousTime);
        Assert.AreEqual(Start.Utc.AddSeconds(1 + jump), change.CurrentTime);
        Assert.IsEmpty(watch.Observe(After(2, jump), Winter));
    }

    [TestMethod]
    public void Gradual_correction_is_not_reported() =>
        Assert.IsFalse(Enumerable.Range(1, 100).Any(second => watch.Observe(After(second, second * 0.01), Winter).Any()));

    [TestMethod]
    public void Daylight_saving_time_changes_the_offset_and_not_the_clock()
    {
        var change = watch.Observe(After(60), Summer).Single();

        Assert.AreEqual("TimeZoneChanged", change.Reason);
        Assert.AreEqual(Start.Utc.AddSeconds(60), change.PreviousTime);
        Assert.AreEqual(Start.Utc.AddSeconds(60), change.CurrentTime);
        Assert.AreEqual(120, change.PreviousZone.UtcOffsetMinutes);
        Assert.AreEqual(180, change.CurrentZone.UtcOffsetMinutes);
    }

    [TestMethod]
    public void A_clock_behind_the_newest_record_was_set_back_during_the_stop()
    {
        var newest = Start.Utc.AddHours(1);

        Assert.AreEqual(new ClockChange("ClockBehindRecordedEvents", newest, Start.Utc, Winter, Winter),
            ClockWatch.BehindRecords(Start, newest, Winter));
        Assert.IsNull(ClockWatch.BehindRecords(Start, Start.Utc.AddHours(-1), Winter));
    }

    [TestMethod]
    public void Without_a_record_nothing_is_known() => Assert.IsNull(ClockWatch.BehindRecords(Start, null, Winter));

    private static Moment After(double seconds, double jump = 0) =>
        new(Start.Utc.AddSeconds(seconds + jump), Start.Counter + TimeSpan.FromSeconds(seconds));
}
