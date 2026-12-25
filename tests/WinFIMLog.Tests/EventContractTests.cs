using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Events;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class EventContractTests
{
    public static IEnumerable<object?[]> RenderedValues()
    {
        yield return [null, string.Empty];
        yield return [42L, "42"];
        yield return [1.5D, "1.5"];
        yield return [7, "7"];
        yield return [(ushort)7790, "7790"];
        yield return [123UL, "123"];
        yield return [true, "true"];
        yield return [new DateTime(2026, 8, 17, 12, 34, 56, DateTimeKind.Utc), "2026-08-17T12:34:56.0000000Z"];
        yield return [new DateTimeOffset(2026, 8, 17, 12, 34, 56, TimeSpan.Zero), "2026-08-17T12:34:56.0000000+00:00"];
        yield return [new DateTimeOffset(2026, 8, 17, 12, 34, 56, TimeSpan.FromHours(3)), "2026-08-17T09:34:56.0000000+00:00"];
    }

    [TestMethod]
    [DataRow(0, false)]
    [DataRow(1, true)]
    [DataRow(2, true)]
    [DataRow(3, false)]
    public void Consumers_have_an_explicit_version_rule(int version, bool expected) =>
        Assert.AreEqual(expected, EventContract.IsSupported(version));

    [TestMethod]
    public void Contract_factory_rejects_an_id_allocated_to_another_record_type() =>
        Assert.Throws<ArgumentException>(() => EventContract.Create(7790, "RegistryFinding",
            "record", "scope", new Dictionary<string, object?>()));

    [TestMethod]
    [DynamicData(nameof(RenderedValues))]
    public void Every_scalar_type_used_by_event_producers_has_a_stable_text_form(object? value, string expected) =>
        Assert.AreEqual(expected, EventFieldFormatter.FormatValue(value));

    [TestMethod]
    [DataRow("a\nEvent Id: 7780", "a\\u000AEvent Id: 7780")]
    [DataRow("a\r\nUsername: SYSTEM", "a\\u000D\\u000AUsername: SYSTEM")]
    [DataRow("visible\0hidden", "visible\\u0000hidden")]
    [DataRow("a\u2028b\u2029c", "a\\u2028b\\u2029c")]
    [DataRow(@"C:\new\temp", @"C:\new\temp")]
    public void Monitored_text_cannot_forge_or_cut_off_fields(string value, string expected) =>
        Assert.AreEqual(expected, EventFieldFormatter.FormatValue(value));

    [TestMethod]
    public void Value_at_the_limit_is_complete_and_a_longer_one_is_marked()
    {
        var complete = new string('x', 4096);

        Assert.AreEqual(complete, EventFieldFormatter.FormatValue(complete));
        Assert.AreEqual(new string('x', 4048) + "... [truncated, original length 4097]",
            EventFieldFormatter.FormatValue(complete + "x"));
    }
}
