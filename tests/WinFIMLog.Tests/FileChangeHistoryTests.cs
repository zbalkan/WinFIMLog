using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.FIM;
using WinFIMLog.Jobs;
using FileAuthor = WinFIMLog.Jobs.FileSystemEventAttributionMonitor.Attribution;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class FileChangeHistoryTests
{
    private const string Path = @"C:\file.txt";
    private const int First = 100;
    private const int Second = 200;
    private const int System = 4;
    private static readonly TimeSpan Now = TimeSpan.FromHours(1);
    private readonly FileChangeHistory history = new();

    [TestMethod]
    public void Each_kind_of_change_names_its_own_program()
    {
        Record(First, FileActions.Change);
        Record(Second, FileActions.Delete);

        AssertFound(First, "High", null, FileActions.Change);
        AssertFound(Second, "High", null, FileActions.Delete | FileActions.Rename);
    }

    [TestMethod]
    public void A_rename_names_the_program_that_renamed()
    {
        Record(First, FileActions.Rename);
        Record(Second, FileActions.Delete);

        AssertFound(First, "High", null, FileActions.Rename);
    }

    [TestMethod]
    public void A_reused_process_id_is_another_program()
    {
        history.Record(Path, FileActions.Change, Author(First) with { ProcessStartedAt = TimeSpan.Zero }, Now);
        history.Record(Path, FileActions.Change, Author(First) with { ProcessStartedAt = TimeSpan.FromSeconds(1) }, Now);

        AssertFound(First, "Low", "SeveralProcesses: p100 (100), p100 (100)");
    }

    [TestMethod]
    public void A_forgotten_candidate_leaves_a_doubt()
    {
        Record(First, FileActions.Delete);
        for (var process = 1000; process < 1016; process++)
        {
            Record(process, FileActions.Change);
        }

        Record(Second, FileActions.Delete);
        AssertFound(Second, "Low", "SeveralProcesses: p200 (200), ...", FileActions.Delete);
    }

    [TestMethod]
    public void An_uncertain_process_is_not_reported_as_certain()
    {
        history.Record(Path, FileActions.Change, Author(First) with { MissingReason = "KernelEventsLost" }, Now);

        AssertFound(First, "Low", "KernelEventsLost");
    }

    [TestMethod]
    public void An_earlier_change_does_not_explain_a_deletion_with_certainty()
    {
        Record(First, FileActions.Change);

        AssertFound(First, "Low", "NoMatchingFileEvent", FileActions.Delete);
    }

    [TestMethod]
    public void Programs_that_cannot_be_told_apart_are_all_named()
    {
        Record(First, FileActions.Change);
        Record(Second, FileActions.Change);

        AssertFound(Second, "Low", "SeveralProcesses: p100 (100), p200 (200)");
    }

    [TestMethod]
    public void A_reported_change_does_not_explain_a_later_one()
    {
        Record(First, FileActions.Change);
        AssertFound(First, "High", null);
        AssertFound(First, "High", null);
        history.CompleteBatch();
        AssertFound(First, "Low", "NoMatchingFileEvent");

        Record(Second, FileActions.Change, 1);
        AssertFound(Second, "High", null, at: 1);
    }

    [TestMethod]
    public void A_program_that_continues_to_write_is_found_again()
    {
        Record(First, FileActions.Change);
        AssertFound(First, "High", null);
        Record(First, FileActions.Change, 1);
        history.CompleteBatch();

        AssertFound(First, "High", null, at: 1);
    }

    [TestMethod]
    public void System_does_not_replace_the_program_it_writes_for()
    {
        Record(First, FileActions.Change);
        Record(System, FileActions.Change);
        AssertFound(First, "High", null);
        history.CompleteBatch();

        Record(System, FileActions.Change, 1);
        AssertFound(First, "Low", "WrittenBySystem", at: 1);
    }

    [TestMethod]
    public void System_alone_is_never_certain()
    {
        Record(System, FileActions.Change);

        AssertFound(System, "Low", "WrittenBySystem");
    }

    [TestMethod]
    public void The_time_of_the_notification_counts_and_not_of_its_handling()
    {
        Record(First, FileActions.Change);
        Record(Second, FileActions.Change, 60);

        AssertFound(First, "High", null);
        AssertFound(Second, "High", null, at: 61);
        Assert.IsFalse(history.TryFind(Path, FileActions.Change, Now + TimeSpan.FromSeconds(30), out _, out _, out _));
    }

    [TestMethod]
    public void A_long_write_belongs_to_its_program_at_any_time()
    {
        for (var second = 0; second <= 60; second += 5)
        {
            Record(First, FileActions.Change, second);
        }

        AssertFound(First, "High", null, at: 30);
    }

    [TestMethod]
    public void A_program_that_only_opened_the_file_is_uncertain()
    {
        Assert.IsFalse(history.IsKnown(Path, Now));
        Record(First, FileActions.None);

        Assert.IsTrue(history.IsKnown(Path, Now));
        AssertFound(First, "Low", "NoMatchingFileEvent");
    }

    [TestMethod]
    public void An_unknown_process_is_not_reported_as_certain()
    {
        history.Record(Path, FileActions.Change, new FileAuthor(First, string.Empty, default, null, null,
            AttributionStatus.Unavailable, "ProcessInstanceNotFound"), Now);

        AssertFound(First, "None", "ProcessInstanceNotFound");
    }

    [TestMethod]
    public void Old_files_are_forgotten()
    {
        Record(First, FileActions.Change);
        history.Record("other", FileActions.Change, Author(First), Now + FileChangeHistory.Retention + TimeSpan.FromSeconds(1));

        Assert.IsFalse(history.TryFind(Path, FileActions.Change, Now, out _, out _, out _));
    }

    private void AssertFound(int process, string expectedConfidence, string? expectedDoubt,
        FileActions wanted = FileActions.Change, int at = 0)
    {
        Assert.IsTrue(history.TryFind(Path, wanted, Now + TimeSpan.FromSeconds(at), out var author, out var confidence, out var doubt));
        Assert.AreEqual(process, author.ProcessID);
        Assert.AreEqual(expectedConfidence, confidence);
        Assert.AreEqual(expectedDoubt, doubt);
    }

    private void Record(int process, FileActions actions, int at = 0) =>
        history.Record(Path, actions, Author(process), Now + TimeSpan.FromSeconds(at));

    private static FileAuthor Author(int process) =>
        new(process, $"p{process}", default, null, null, AttributionStatus.Attributed, null);
}
