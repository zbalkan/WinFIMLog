using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class CursorlessSnapshotConvergenceTests
{
    private readonly List<string> observed = [];

    [TestMethod]
    public void An_item_that_keeps_changing_does_not_prevent_the_baseline()
    {
        var version = 0;
        var result = Capture([Member("busy", "0"), Member("calm", "x")], [Member("busy", "1"), Member("calm", "x")],
            path => Member(path, $"new {++version}"));

        Assert.HasCount(2, result.Members);
        Assert.AreEqual($"new {version}", Hash(result, "busy"), "The last observation is kept.");
        CollectionAssert.AreEqual(new[] { "busy" }, result.StillChanging.ToArray());
    }

    [TestMethod]
    public void Only_items_that_differ_are_observed_again()
    {
        var result = Capture([Member("a", "1"), Member("b", "1")], [Member("a", "2"), Member("b", "1")],
            path => Member(path, "2"));

        CollectionAssert.AreEqual(new[] { "a" }, observed);
        Assert.AreEqual("2", Hash(result, "a"));
        Assert.IsEmpty(result.StillChanging);
    }

    [TestMethod]
    public void An_item_that_one_scan_missed_is_kept_only_if_it_exists()
    {
        var result = Capture([Member("moved", "1"), Member("deleted", "1")], [Member("added", "1")],
            path => path == "deleted" ? null : Member(path, "1"));

        CollectionAssert.AreEquivalent(new[] { "moved", "added" }, result.Members.Select(x => x.Identity).ToArray());
        Assert.IsEmpty(result.StillChanging);
    }

    [TestMethod]
    public void An_item_deleted_at_the_last_check_is_not_listed()
    {
        var checks = 0;
        var result = Capture([Member("a", "1")], [Member("a", "2")],
            path => ++checks == 3 ? null : Member(path, $"new {checks}"));

        Assert.IsEmpty(result.Members);
        Assert.IsEmpty(result.StillChanging);
    }

    [TestMethod]
    public void A_file_that_was_scanned_just_before_the_checks_still_counts_as_changing()
    {
        // The file changes only while the checks wait, so a check without a wait sees no change.
        var version = 1;
        var result = CursorlessSnapshotConvergence.Capture(() => [Member("busy", "0")], _ => [Member("busy", "1")],
            path => Member(path, $"{version}"), () => version++);

        CollectionAssert.AreEqual(new[] { "busy" }, result.StillChanging.ToArray());
    }

    [TestMethod]
    public void Overlapping_folders_give_one_member_per_item()
    {
        var result = Capture([Member("a", "1"), Member("A", "1")], [Member("a", "1"), Member("A", "1")],
            path => Member(path, "1"));

        Assert.HasCount(1, result.Members);
    }

    private SnapshotObservation Capture(IReadOnlyList<BaselineMember> first, IReadOnlyList<BaselineMember> second,
        Func<string, BaselineMember?> observe) =>
        CursorlessSnapshotConvergence.Capture(() => first, _ => second, path =>
        {
            observed.Add(path);
            return observe(path);
        }, () => { });

    private static string? Hash(SnapshotObservation result, string identity) =>
        result.Members.Single(x => x.Identity == identity).ContentHash;

    private static BaselineMember Member(string identity, string hash) => new()
    {
        Identity = identity,
        Path = identity,
        NodeType = SnapshotNodeType.File,
        HashState = HashEvidenceState.Hashed,
        ContentHash = hash,
        AclState = EvidenceAvailability.Available
    };
}
