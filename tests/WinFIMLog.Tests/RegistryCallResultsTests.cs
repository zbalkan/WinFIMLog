using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.FIM;
using WinFIMLog.Jobs;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class RegistryCallResultsTests
{
    private const long AccessDenied = -1073741790;
    private const long FollowLink = 260;
    private const long Created = 1;
    private const long Opened = 2;
    private readonly RegistryCallResults results = new();

    [TestMethod]
    [DataRow(0L, Created, false, DisplayName = "created")]
    [DataRow(0L, 0L, false, DisplayName = "unknown")]
    [DataRow(0L, Opened, true, DisplayName = "opened")]
    [DataRow(AccessDenied, 0L, true, DisplayName = "refused")]
    public void Only_an_opened_or_refused_key_is_not_a_creation(long status, long disposition, bool expected)
    {
        results.Record(7, RegistryCall.CreateKey, 10.5, status, disposition);

        Assert.AreEqual(expected, results.ChangedNothing(7, RegistryCall.CreateKey, 10, 11));
    }

    [TestMethod]
    [DataRow(Created, false)]
    [DataRow(Opened, true)]
    public void The_result_after_following_a_registry_link_counts(long disposition, bool expected)
    {
        results.Record(7, RegistryCall.CreateKey, 10.4, FollowLink, 0);
        results.Record(7, RegistryCall.CreateKey, 10.5, 0, disposition);

        Assert.AreEqual(expected, results.ChangedNothing(7, RegistryCall.CreateKey, 10, 11));
    }

    [TestMethod]
    public void A_link_without_a_final_result_is_kept()
    {
        results.Record(7, RegistryCall.CreateKey, 10.4, FollowLink, 0);

        Assert.IsFalse(results.ChangedNothing(7, RegistryCall.CreateKey, 10, 11));
    }

    [TestMethod]
    [DataRow(3)]
    [DataRow(6)]
    public void Only_a_refused_deletion_is_not_a_deletion(int id)
    {
        var call = (RegistryCall)id;
        results.Record(7, call, 10.5, 0, null);
        Assert.IsFalse(results.ChangedNothing(7, call, 10, 11));

        results.Record(7, call, 10.5, AccessDenied, null);
        Assert.IsTrue(results.ChangedNothing(7, call, 10, 11));
    }

    [TestMethod]
    [DataRow(0L, false, DisplayName = "last write time")]
    [DataRow(2L, false, DisplayName = "control flags")]
    [DataRow(5L, true, DisplayName = "handle tags")]
    public void Only_tagging_a_handle_is_not_a_change_of_the_key(long kind, bool expected)
    {
        results.Record(7, RegistryCall.SetInformation, 10.5, 0, kind);

        Assert.AreEqual(expected, results.ChangedNothing(7, RegistryCall.SetInformation, 10, 11));
    }

    [TestMethod]
    public void A_call_without_its_own_result_is_kept()
    {
        Assert.IsFalse(results.ChangedNothing(7, RegistryCall.CreateKey, 10, 11), "no result");

        results.Record(8, RegistryCall.CreateKey, 10.5, 0, Opened);
        Assert.IsFalse(results.ChangedNothing(7, RegistryCall.CreateKey, 10, 11), "another thread");

        results.Record(7, RegistryCall.DeleteKey, 10.5, AccessDenied, null);
        Assert.IsFalse(results.ChangedNothing(7, RegistryCall.CreateKey, 10, 11), "another call");

        results.Record(7, RegistryCall.CreateKey, 10.5, 0, Opened);
        Assert.IsFalse(results.ChangedNothing(7, RegistryCall.CreateKey, 11, 12), "an earlier call whose event was lost");

        results.Record(7, RegistryCall.CreateKey, 10.5, 0, Opened);
        Assert.IsFalse(results.ChangedNothing(7, RegistryCall.CreateKey, 9, 10), "a later call");
    }

    [TestMethod]
    public void Written_data_belongs_to_its_own_call()
    {
        var first = new RegistryValueWrite(1, 2, [1, 2]);
        var second = new RegistryValueWrite(1, 2, [3, 4]);
        results.Record(7, RegistryCall.SetValue, 10.5, 0, null, first);
        Assert.IsFalse(results.ChangedNothing(7, RegistryCall.SetValue, 10, 11, out var written));
        Assert.AreSame(first, written);

        results.Record(7, RegistryCall.SetValue, 11.5, 0, null, second);
        Assert.IsFalse(results.ChangedNothing(7, RegistryCall.SetValue, 12, 13, out written));
        Assert.IsNull(written, "data of an earlier call whose event was lost");
    }

    [TestMethod]
    public void A_refused_write_is_not_a_change()
    {
        results.Record(7, RegistryCall.SetValue, 10.5, AccessDenied, null, new RegistryValueWrite(1, 2, [1, 2]));

        Assert.IsTrue(results.ChangedNothing(7, RegistryCall.SetValue, 10, 11));
    }

    [TestMethod]
    public void A_result_is_used_for_one_event_only()
    {
        results.Record(7, RegistryCall.CreateKey, 10.5, 0, Opened);

        Assert.IsTrue(results.ChangedNothing(7, RegistryCall.CreateKey, 10, 11));
        Assert.IsFalse(results.ChangedNothing(7, RegistryCall.CreateKey, 10, 11));
    }
}
