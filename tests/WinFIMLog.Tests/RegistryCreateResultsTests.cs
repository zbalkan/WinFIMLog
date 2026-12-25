using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Jobs;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class RegistryCreateResultsTests
{
    private const long AccessDenied = -1073741790;
    private readonly RegistryCreateResults results = new();

    [TestMethod]
    [DataRow(0L, 1L, false, DisplayName = "created")]
    [DataRow(0L, 2L, true, DisplayName = "opened")]
    [DataRow(0L, 0L, false, DisplayName = "unknown")]
    [DataRow(AccessDenied, 0L, true, DisplayName = "refused")]
    public void Only_an_opened_or_refused_key_is_not_a_creation(long status, long disposition, bool expected)
    {
        results.Record(7, @"Software\Example", 10.5, status, disposition);

        Assert.AreEqual(expected, results.CreatedNothing(7, @"SOFTWARE\Example", 10));
    }

    [TestMethod]
    public void A_creation_without_a_matching_result_is_kept()
    {
        Assert.IsFalse(results.CreatedNothing(7, "Example", 10), "no result");

        results.Record(8, "Example", 10.5, 0, 2);
        Assert.IsFalse(results.CreatedNothing(7, "Example", 10), "another thread");

        results.Record(7, "Other", 10.5, 0, 2);
        Assert.IsFalse(results.CreatedNothing(7, "Example", 10), "another key");

        results.Record(7, "Example", 10.5, 0, 2);
        Assert.IsFalse(results.CreatedNothing(7, "Example", 11), "an earlier call whose event was lost");
    }

    [TestMethod]
    public void A_result_is_used_for_one_event_only()
    {
        results.Record(7, "Example", 10.5, 0, 2);

        Assert.IsTrue(results.CreatedNothing(7, "Example", 10));
        Assert.IsFalse(results.CreatedNothing(7, "Example", 10));
    }
}
