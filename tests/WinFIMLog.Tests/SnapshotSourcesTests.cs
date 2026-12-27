using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using WinFIMLog.Configuration;
using WinFIMLog.Data;
using WinFIMLog.Health;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Tests;

/// <summary>A drive or the registry of a user can be absent for a while. That is not a change of its items.</summary>
[TestClass]
public sealed class SnapshotSourcesTests
{
    private LiteDbContext context = null!;
    private string databasePath = null!;
    private BaselineRepository repository = null!;
    private DirectoryInfo root = null!;

    [TestInitialize]
    public void Initialise()
    {
        databasePath = UnlistedItemsTests.DatabasePath();
        context = UnlistedItemsTests.Context(databasePath);
        repository = new BaselineRepository(context);
        root = new DirectoryInfo(Path.GetFullPath(Directory.CreateTempSubdirectory("winfimlog-source-").FullName));
    }

    [TestCleanup]
    public void Cleanup()
    {
        context.Dispose();
        UnlistedItemsTests.DeleteDatabase(databasePath);
        if (root.Exists)
        {
            root.Delete(true);
        }
    }

    [TestMethod]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\X", @"HKEY_LOCAL_MACHINE")]
    [DataRow(@"HKEY_USERS\S-1-5-21-1\Software\X", @"HKEY_USERS\S-1-5-21-1")]
    [DataRow(@"HKEY_USERS\S-1-5-21-1", @"HKEY_USERS\S-1-5-21-1")]
    public void Each_registry_hive_is_one_source(string path, string source) =>
        Assert.AreEqual(source, SnapshotSources.Of(path));

    [TestMethod]
    public async Task Items_of_an_absent_source_are_compared_when_it_returns()
    {
        var kept = Path.Combine(root.FullName, "kept.txt");
        var changed = Path.Combine(root.FullName, "changed.txt");
        var deleted = Path.Combine(root.FullName, "deleted.txt");
        foreach (var file in new[] { kept, changed, deleted })
        {
            File.WriteAllText(file, "before");
        }

        Assert.IsTrue(await Snapshot(SnapshotSourceState.Available));
        var away = root.FullName + "-away";
        Directory.Move(root.FullName, away);
        var health = new Gaps();

        // Twice, because the kept state must itself be kept.
        Assert.IsTrue(await Snapshot(SnapshotSourceState.Unavailable, health));
        Assert.IsTrue(await Snapshot(SnapshotSourceState.Unavailable));

        Assert.IsEmpty(repository.PendingResults());
        Assert.HasCount(1, health.Scopes);
        Directory.Move(away, root.FullName);
        File.WriteAllText(changed, "after!");
        File.Delete(deleted);
        Assert.IsTrue(await Snapshot(SnapshotSourceState.Available));
        Assert.AreSequenceEqual([(ReconciliationChange.Changed, changed), (ReconciliationChange.Deleted, deleted)],
            repository.PendingResults().Where(x => x.OldPath != root.FullName).Select(x => (x.Change, x.OldPath!)).Order());
    }

    [TestMethod]
    public async Task A_source_that_appears_for_the_first_time_is_recorded_without_findings()
    {
        Assert.IsTrue(await Snapshot(SnapshotSourceState.Unavailable));
        File.WriteAllText(Path.Combine(root.FullName, "first.txt"), "first");
        Assert.IsTrue(await Snapshot(SnapshotSourceState.Available));
        Assert.IsEmpty(repository.PendingResults());

        var second = Path.Combine(root.FullName, "second.txt");
        File.WriteAllText(second, "second");
        Assert.IsTrue(await Snapshot(SnapshotSourceState.Available));

        Assert.AreEqual(second, repository.PendingResults().Single(x => x.Change == ReconciliationChange.Created).NewPath);
    }

    [TestMethod]
    public async Task Items_of_a_source_that_is_gone_for_good_are_deleted()
    {
        File.WriteAllText(Path.Combine(root.FullName, "file.txt"), "text");
        Assert.IsTrue(await Snapshot(SnapshotSourceState.Available));
        root.Delete(true);

        Assert.IsTrue(await Snapshot(SnapshotSourceState.Gone));

        Assert.HasCount(2, repository.PendingResults());
        Assert.IsTrue(repository.PendingResults().All(x => x.Change == ReconciliationChange.Deleted));
    }

    [TestMethod]
    public async Task Other_monitored_registry_keys_do_not_restart_the_comparison_of_files()
    {
        var file = Path.Combine(root.FullName, "file.txt");
        File.WriteAllText(file, "before");
        var configuration = SettingsAtomicPublicationTests.GenerationForTest("scope 1", root.FullName) with { HashLimitMB = 1 };
        Assert.IsTrue(await UnlistedItemsTests.Service(repository, configuration).RunFileSystemSnapshot(CancellationToken.None));
        File.WriteAllText(file, "after!");

        Assert.IsTrue(await UnlistedItemsTests.Service(repository, configuration with
        {
            ScopeHash = "scope 2",
            MonitoredKeys = [@"HKEY_LOCAL_MACHINE\SOFTWARE\Other"]
        }).RunFileSystemSnapshot(CancellationToken.None));

        Assert.AreEqual(file, repository.PendingResults().Single().NewPath);
    }

    [TestMethod]
    public void Baselines_of_an_earlier_scope_are_deleted()
    {
        foreach (var scope in new[] { "one", "two", "three" })
        {
            var baseline = repository.Begin(BaselineSource.Registry, scope, scope);
            repository.ReconcileAndComplete(baseline, []);
            repository.CompactAfterCompletion(baseline);
        }

        Assert.AreEqual("three", context.Baselines.FindAll().Single().SourceIdentity);
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public async Task A_drive_that_disappears_does_not_fail_the_snapshot_or_delete_its_items()
    {
        const string drive = "Q:";
        Assert.IsFalse(Directory.Exists(drive + @"\"));
        File.WriteAllText(Path.Combine(root.FullName, "file.txt"), "text");
        var service = UnlistedItemsTests.Service(repository, SettingsAtomicPublicationTests.GenerationForTest("scope", drive + @"\"));
        Run("subst.exe", drive, root.FullName);
        try
        {
            Assert.IsTrue(await service.RunFileSystemSnapshot(CancellationToken.None));
        }
        finally
        {
            Run("subst.exe", drive, "/D");
        }

        Assert.IsTrue(await service.RunFileSystemSnapshot(CancellationToken.None));

        Assert.IsEmpty(repository.PendingResults());
        Assert.IsTrue(repository.Members(LatestBaseline().Id).Any(x => x.Path == @"Q:\file.txt"));
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public async Task Changes_are_found_although_another_user_is_signed_in()
    {
        const string sid = "S-1-5-21-1111111111-2222222222-3333333333-4444";
        const string profile = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid;
        var name = $"WinFIMLogTests-{Guid.NewGuid():N}";
        var hive = Path.Combine(root.FullName, "user.hive");
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(name + @"\" + name))
            {
                key.SetValue("Autostart", "user");
            }

            Run("reg.exe", "save", @"HKCU\" + name, hive);
            using (var machine = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\" + name))
            {
                machine.SetValue("Autostart", "before");
            }

            Registry.LocalMachine.CreateSubKey(profile).Dispose();
            string[] keys = [@"HKEY_LOCAL_MACHINE\SOFTWARE\" + name, @"HKEY_CURRENT_USER\" + name];
            var service = UnlistedItemsTests.Service(repository, new EffectiveSettings
            {
                ScopeHash = "scope",
                MonitoredKeys = keys,
                RegistryScopeMatcher = new RegistryScopeMatcher(keys, [])
            });
            Assert.IsTrue(await service.RunRegistrySnapshot(CancellationToken.None));
            Run("reg.exe", "load", @"HKU\" + sid, hive);
            try
            {
                Assert.IsTrue(await service.RunRegistrySnapshot(CancellationToken.None));
                Assert.IsEmpty(repository.PendingResults(), "The keys of a new user are not changes.");
            }
            finally
            {
                Run("reg.exe", "unload", @"HKU\" + sid);
            }

            Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\" + name, "Autostart", "after");
            Assert.IsTrue(await service.RunRegistrySnapshot(CancellationToken.None));
            Assert.AreEqual(@"HKEY_LOCAL_MACHINE\SOFTWARE\" + name + @"\Autostart", repository.PendingResults().Single().NewPath);

            Run("reg.exe", "load", @"HKU\" + sid, hive);
            try
            {
                Registry.SetValue(@"HKEY_USERS\" + sid + @"\" + name, "Autostart", "changed while away");
                Assert.IsTrue(await service.RunRegistrySnapshot(CancellationToken.None));
            }
            finally
            {
                Run("reg.exe", "unload", @"HKU\" + sid);
            }

            Assert.HasCount(2, repository.PendingResults());
            Assert.IsTrue(repository.PendingResults().Any(x => x.NewPath == @"HKEY_USERS\" + sid + @"\" + name + @"\Autostart" &&
                x.Change == ReconciliationChange.Changed));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(name, false);
            Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\" + name, false);
            Registry.LocalMachine.DeleteSubKeyTree(profile, false);
        }
    }

    private BaselineMetadata LatestBaseline() => context.Baselines.FindAll().MaxBy(x => x.Sequence)!;

    private Task<bool> Snapshot(SnapshotSourceState state, IHealthReporter? health = null) => UnlistedItemsTests.Service(repository,
        SettingsAtomicPublicationTests.GenerationForTest("scope", root.FullName) with { HashLimitMB = 1 }, _ => state, health).RunFileSystemSnapshot(CancellationToken.None);

    private static void Run(string program, params string[] arguments)
    {
        // A handle that .NET has not closed yet keeps a registry hive loaded.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode, $"{program} {string.Join(' ', arguments)}: {output}");
    }

    private sealed class Gaps : IHealthReporter
    {
        internal List<string> Scopes { get; } = [];

        public void CoverageGap(string source, string scope, string reason, long lostCount = 1) => Scopes.Add(scope);

        public void SinkFailure(string sink, string reason, int attempt)
        { }

        public void SourceRecovered(string source, string scope, string action)
        { }
    }
}
