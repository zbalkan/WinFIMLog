using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.FIM;
using WinFIMLog.Utils;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class FileSystemNotificationWindowTests
{
    [TestMethod]
    public void Create_and_changed_burst_remains_one_creation()
    {
        var records = FileSystemNotificationWindow.Normalize([
            Notification(@"C:\new.txt", ChangeCategory.Created),
            Notification(@"C:\new.txt", ChangeCategory.Changed),
            Notification(@"C:\new.txt", ChangeCategory.Changed)]);

        Assert.HasCount(1, records);
        Assert.AreEqual(ChangeCategory.Created, records[0].Category);
    }

    [TestMethod]
    public void Rename_replaces_preceding_old_path_change_and_absorbs_destination_change()
    {
        var rename = new RawFileSystemNotification(@"C:\", @"C:\new.txt", ChangeCategory.Changed,
            Moment.Now, @"C:\old.txt", @"C:\new.txt");
        var records = FileSystemNotificationWindow.Normalize([
            Notification(@"C:\old.txt", ChangeCategory.Changed), rename,
            Notification(@"C:\new.txt", ChangeCategory.Changed)]);

        Assert.HasCount(1, records);
        Assert.AreEqual(rename, records[0]);
    }

    [TestMethod]
    public void Create_then_delete_is_not_collapsed_because_both_are_integrity_relevant()
    {
        var records = FileSystemNotificationWindow.Normalize([
            Notification(@"C:\temporary.txt", ChangeCategory.Created),
            Notification(@"C:\temporary.txt", ChangeCategory.Deleted)]);

        Assert.HasCount(2, records);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public void One_certain_change_makes_the_folded_change_certain(bool firstUncertain, bool secondUncertain)
    {
        var records = FileSystemNotificationWindow.Normalize([
            Notification(@"C:\file.txt", ChangeCategory.Changed) with { NeedsConfirmation = firstUncertain },
            Notification(@"C:\file.txt", ChangeCategory.Changed) with { NeedsConfirmation = secondUncertain }]);

        Assert.HasCount(1, records);
        Assert.IsFalse(records[0].NeedsConfirmation);
    }

    [TestMethod]
    [DataRow(ChangeCategory.Created)]
    [DataRow(ChangeCategory.Deleted)]
    public void Early_metadata_notification_does_not_add_a_second_finding(ChangeCategory category)
    {
        var records = FileSystemNotificationWindow.Normalize([
            Notification(@"C:\file.txt", ChangeCategory.Changed) with { NeedsConfirmation = true },
            Notification(@"C:\file.txt", category)]);

        Assert.HasCount(1, records);
        Assert.AreEqual(category, records[0].Category);
        Assert.IsFalse(records[0].NeedsConfirmation);
    }

    [TestMethod]
    public void Certain_change_before_a_deletion_is_kept()
    {
        var records = FileSystemNotificationWindow.Normalize([
            Notification(@"C:\file.txt", ChangeCategory.Changed),
            Notification(@"C:\file.txt", ChangeCategory.Deleted)]);

        Assert.AreSequenceEqual([ChangeCategory.Changed, ChangeCategory.Deleted], records.Select(record => record.Category));
    }

    private static RawFileSystemNotification Notification(string path, ChangeCategory category) =>
        new(@"C:\", path, category, Moment.Now);
}
