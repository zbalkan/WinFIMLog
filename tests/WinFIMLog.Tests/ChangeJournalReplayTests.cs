using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Data;
using WinFIMLog.FIM;
using WinFIMLog.Health;
using WinFIMLog.Jobs;

namespace WinFIMLog.Tests;

/// <summary>Uses the real change journal. CI creates one, because a drive of Windows Server can be without.</summary>
[TestClass]
[OSCondition(OperatingSystems.Windows)]
public sealed class ChangeJournalReplayTests
{
    private readonly string databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-journal-{Guid.NewGuid():N}.db");
    private readonly HealthMetrics capture = new();
    private readonly List<string> gaps = [];
    private readonly ChangeBuffer<FileSystemChange> output = new();
    private LiteDbContext context = null!;
    private string drive = null!;
    private string outside = null!;
    private DirectoryInfo parent = null!;
    private string root = null!;

    [TestInitialize]
    public void Start()
    {
        // The temporary folder can have a short name, but the journal contains the long one.
        parent = new DirectoryInfo(Path.GetFullPath(Directory.CreateTempSubdirectory("winfimlog-journal-").FullName));
        root = parent.CreateSubdirectory("monitored").FullName;
        outside = parent.CreateSubdirectory("outside").FullName;
        drive = root[..2];
        context = new LiteDbContext(Options.Create(new LiteDbOptions { DatabasePath = databasePath }));
        using var journal = ChangeJournal.Open(drive);
        if (journal.Query() is null)
        {
            Assert.Inconclusive($"{drive} has no change journal. Create it with: fsutil usn createjournal m=0x2000000 a=0x400000 {drive}");
        }
    }

    [TestCleanup]
    public void Stop()
    {
        context.Dispose();
        File.Delete(databasePath);
        parent.Delete(true);
    }

    [TestMethod]
    public async Task Only_what_vanished_from_the_monitored_folder_is_reported()
    {
        var replay = await Running();
        var before = DateTimeOffset.UtcNow;

        var temporary = Write(root, "temporary.exe");
        File.Delete(temporary);
        Write(root, "still there.txt");
        File.Delete(Write(outside, "outside.exe"));
        File.Delete(Write(root, "excluded.log"));

        var changes = await AfterGap(replay);
        Assert.AreSequenceEqual([$"Created {temporary}", $"Deleted {temporary}"], changes.Select(Text));
        foreach (var change in changes)
        {
            Assert.AreEqual("ChangeJournal", change.DateTimeSource);
            Assert.AreEqual("scope", change.ScopeHash);
            Assert.IsTrue(change.DateTime >= before.AddSeconds(-1) && change.DateTime <= DateTimeOffset.UtcNow.AddSeconds(1), $"{change.DateTime:O}");
        }

        Assert.IsEmpty(gaps);
    }

    [TestMethod]
    public async Task A_file_in_a_deleted_folder_has_its_path()
    {
        var replay = await Running();

        var folder = Directory.CreateDirectory(Path.Combine(root, "outer", "inner")).FullName;
        var file = Write(folder, "file.exe");
        Directory.Delete(Path.Combine(root, "outer"), true);

        var changes = await AfterGap(replay);
        Assert.Contains($"Deleted {file}", changes.Select(Text));
        Assert.Contains($"Deleted {folder}", changes.Select(Text));
        Assert.IsEmpty(gaps);
    }

    [TestMethod]
    public async Task A_file_that_was_moved_in_renamed_and_moved_out_is_reported_with_each_name()
    {
        var source = Write(outside, "tool.exe");
        var replay = await Running();

        var first = Path.Combine(root, "first.exe");
        var second = Path.Combine(root, "second.exe");
        File.Move(source, first);
        File.Move(first, second);
        File.Move(second, source);

        Assert.AreSequenceEqual([$"Created {first}", $"Deleted {first}", $"Created {second}", $"Deleted {second}"],
            (await AfterGap(replay)).Select(Text));
    }

    [TestMethod]
    public async Task A_folder_that_was_moved_away_later_does_not_hide_its_former_content()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "folder")).FullName;
        var replay = await Running();

        var file = Write(folder, "file.exe");
        File.Delete(file);
        Directory.Move(folder, Path.Combine(outside, "folder"));

        Assert.AreSequenceEqual([$"Created {file}", $"Deleted {file}", $"Deleted {folder}"], (await AfterGap(replay)).Select(Text));
    }

    [TestMethod]
    public async Task Without_a_gap_nothing_is_reported()
    {
        var replay = await Running();

        File.Delete(Write(root, "temporary.exe"));
        await replay.UpdateAsync();

        Assert.IsEmpty(Take());
    }

    [TestMethod]
    public async Task The_position_survives_a_restart()
    {
        await (await Running()).UpdateAsync(stopping: true);

        var file = Write(root, "temporary.exe");
        File.Delete(file);

        Assert.AreSequenceEqual([$"Created {file}", $"Deleted {file}"], (await AfterGap(Replay())).Select(Text));
    }

    [TestMethod]
    public async Task A_change_that_was_not_stored_before_a_crash_is_found_again()
    {
        var replay = await Running();
        var file = Write(root, "temporary.exe");
        File.Delete(file);
        capture.Admitted(TimeSpan.FromSeconds(1));

        // A large file can keep the queue waiting for longer than the interval.
        await replay.UpdateAsync();
        await replay.UpdateAsync();
        await replay.UpdateAsync();

        Assert.AreSequenceEqual([$"Created {file}", $"Deleted {file}"], (await AfterGap(Replay())).Select(Text));
    }

    [TestMethod]
    [DataRow(1, "JournalRecreated")]
    [DataRow(0, "JournalOverwritten")]
    public async Task A_position_that_the_journal_no_longer_has_is_a_coverage_gap(int otherJournal, string reason)
    {
        await (await Running()).UpdateAsync(stopping: true);
        var stored = context.JournalPositions.FindById(drive);
        stored.JournalId += otherJournal;
        stored.Position = -1;
        context.JournalPositions.Update(stored);

        await AfterGap(Replay());

        // An old entry can also be in a folder that only the system account can open.
        Assert.AreEqual(reason, gaps[0]);
    }

    private static string Text(FileSystemChange change) => $"{change.ChangeCategory} {change.FullPath}";

    private static string Write(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, name);
        return path;
    }

    private async Task<List<FileSystemChange>> AfterGap(ChangeJournalReplay replay)
    {
        replay.Request();
        await replay.UpdateAsync();
        return Take();
    }

    private ChangeJournalReplay Replay() => new(
        new Settings(new EffectiveSettings
        {
            ScopeHash = "scope",
            MonitoredPaths = [root],
            ExcludedExtensionsPattern = new(@"\.log$")
        }), context, output, capture, new Health(gaps), NullLogger<ChangeJournalReplay>.Instance);

    /// <summary>Returns a replay whose last safe position is the present.</summary>
    private async Task<ChangeJournalReplay> Running()
    {
        var replay = Replay();
        await replay.UpdateAsync();
        await replay.UpdateAsync();
        return replay;
    }

    private List<FileSystemChange> Take() => output.Peek(output.Count());

    private sealed class Health(List<string> gaps) : IHealthReporter
    {
        public void CoverageGap(string source, string scope, string reason, long lostCount = 1) => gaps.Add(reason);

        public void SinkFailure(string sink, string reason, int attempt) => throw new NotSupportedException();

        public void SourceRecovered(string source, string scope, string action) => throw new NotSupportedException();
    }
}
