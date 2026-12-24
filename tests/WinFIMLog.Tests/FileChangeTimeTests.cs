using System;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.FIM;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class FileChangeTimeTests
{
    private static readonly DateTimeOffset Notified = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void Notification_for_a_file_that_changed_long_ago_is_not_a_change() =>
        Assert.IsFalse(FileChangeTime.Confirms(Notified.AddMinutes(-1), Notified));

    [TestMethod]
    [DataRow(-5)]
    [DataRow(0)]
    [DataRow(5)]
    public void Notification_close_to_the_change_time_is_a_change(int seconds) =>
        Assert.IsTrue(FileChangeTime.Confirms(Notified.AddSeconds(seconds), Notified));

    [TestMethod]
    public void Unknown_change_time_keeps_the_evidence() => Assert.IsTrue(FileChangeTime.Confirms(null, Notified));

    [TestMethod]
    [DataRow(long.MinValue)]
    [DataRow(-1)]
    [DataRow(0)]
    [DataRow(2650467744000000000)]
    [DataRow(long.MaxValue)]
    public void Forged_impossible_time_is_unknown_and_does_not_throw(long fileTime) =>
        Assert.IsNull(FileChangeTime.FromFileTime(fileTime));

    [TestMethod]
    [DataRow(1)]
    [DataRow(2650467743999999999)]
    public void Every_valid_time_is_converted(long fileTime) =>
        Assert.AreEqual(fileTime, FileChangeTime.FromFileTime(fileTime)!.Value.UtcDateTime.ToFileTimeUtc());

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void Reading_keeps_the_change_time_and_every_metadata_change_moves_it()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "content");
            var written = File.GetLastWriteTimeUtc(path);
            var before = FileChangeTime.TryGet(path);
            Assert.IsNotNull(before);

            Thread.Sleep(50);
            _ = File.ReadAllBytes(path);
            Assert.AreEqual(before, FileChangeTime.TryGet(path));

            File.SetAttributes(path, FileAttributes.Hidden);
            var hidden = FileChangeTime.TryGet(path);
            Assert.IsTrue(hidden > before);

            Thread.Sleep(50);
            File.SetLastWriteTimeUtc(path, written.AddYears(-1));
            Assert.IsTrue(FileChangeTime.TryGet(path) > hidden);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void Directories_have_a_change_time_and_missing_files_have_none()
    {
        Assert.IsNotNull(FileChangeTime.TryGet(Path.GetTempPath()));
        Assert.IsNull(FileChangeTime.TryGet(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
    }
}
