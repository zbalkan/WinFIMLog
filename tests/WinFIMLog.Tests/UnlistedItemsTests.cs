using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using WinFIMLog.Configuration;
using WinFIMLog.Data;
using WinFIMLog.Health;
using WinFIMLog.Integrity;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Tests;

/// <summary>A folder or key that cannot be read says nothing about whether its content still exists.</summary>
[TestClass]
public sealed class UnlistedItemsTests
{
    private static readonly SecurityIdentifier Everyone = new("S-1-1-0");

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public async Task Files_in_a_folder_that_cannot_be_listed_are_not_reported_as_deleted()
    {
        // The runner's temporary folder can have a short name, which findings do not show.
        var root = new DirectoryInfo(Path.GetFullPath(Directory.CreateTempSubdirectory("winfimlog-unlisted-").FullName));
        var folder = root.CreateSubdirectory("locked");
        var kept = Path.Combine(folder.FullName, "kept.txt");
        var deleted = Path.Combine(folder.FullName, "deleted.txt");
        File.WriteAllText(kept, "kept");
        File.WriteAllText(deleted, "deleted");
        var denyListing = new FileSystemAccessRule(Everyone, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var databasePath = DatabasePath();
        using var context = Context(databasePath);
        try
        {
            var repository = new BaselineRepository(context);
            var service = Service(repository, SettingsAtomicPublicationTests.GenerationForTest("scope", root.FullName));
            Assert.IsTrue(await service.RunFileSystemSnapshot(CancellationToken.None));

            File.Delete(deleted);
            var security = folder.GetAccessControl();
            security.AddAccessRule(denyListing);
            folder.SetAccessControl(security);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => Directory.GetFiles(folder.FullName));

            Assert.IsTrue(await service.RunFileSystemSnapshot(CancellationToken.None));

            Assert.AreSequenceEqual([deleted], DeletedPaths(repository));
        }
        finally
        {
            var security = folder.GetAccessControl();
            security.RemoveAccessRule(denyListing);
            folder.SetAccessControl(security);
            root.Delete(true);
            DeleteDatabase(databasePath);
        }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public async Task A_new_file_in_a_folder_that_cannot_be_listed_is_found()
    {
        var root = new DirectoryInfo(Path.GetFullPath(Directory.CreateTempSubdirectory("winfimlog-hidden-").FullName));
        var folder = root.CreateSubdirectory("locked");
        var denyListing = new FileSystemAccessRule(Everyone, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var databasePath = DatabasePath();
        using var context = Context(databasePath);
        try
        {
            var security = folder.GetAccessControl();
            security.AddAccessRule(denyListing);
            folder.SetAccessControl(security);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => Directory.GetFiles(folder.FullName));
            var repository = new BaselineRepository(context);
            var service = Service(repository, SettingsAtomicPublicationTests.GenerationForTest("scope", root.FullName));
            Assert.IsTrue(await service.RunFileSystemSnapshot(CancellationToken.None));

            var hidden = Path.Combine(folder.FullName, "hidden.txt");
            File.WriteAllText(hidden, "hidden");
            MftFileListTests.FlushVolume(root.FullName);
            Assert.IsTrue(await service.RunFileSystemSnapshot(CancellationToken.None));

            Assert.AreSequenceEqual([hidden], repository.PendingResults()
                .Where(x => x.Change == ReconciliationChange.Created).Select(x => x.NewPath!));
        }
        finally
        {
            var security = folder.GetAccessControl();
            security.RemoveAccessRule(denyListing);
            folder.SetAccessControl(security);
            root.Delete(true);
            DeleteDatabase(databasePath);
        }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public async Task Content_of_a_registry_key_that_cannot_be_read_is_not_reported_as_deleted()
    {
        var path = $@"Software\WinFIMLogTests\{Guid.NewGuid():N}";
        using (var locked = Registry.CurrentUser.CreateSubKey(path + @"\Locked"))
        {
            locked.SetValue("Value", 1);
            locked.SetValue(@"C:\Value with a path as its name", 1);
            using var child = locked.CreateSubKey("Child");
            child.SetValue("Nested", 1);
            using var gone = locked.CreateSubKey("Gone");
            gone.SetValue("Nested", 1);
        }

        var denyReading = new RegistryAccessRule(Everyone, RegistryRights.QueryValues | RegistryRights.EnumerateSubKeys,
            AccessControlType.Deny);
        var databasePath = DatabasePath();
        using var context = Context(databasePath);
        try
        {
            var configured = @"HKEY_CURRENT_USER\" + path;
            var repository = new BaselineRepository(context);
            var service = Service(repository, new EffectiveSettings
            {
                ScopeHash = "scope",
                MonitoredKeys = [configured],
                RegistryScopeMatcher = new RegistryScopeMatcher([configured], [])
            });
            Assert.IsTrue(await service.RunRegistrySnapshot(CancellationToken.None));

            Registry.CurrentUser.DeleteSubKeyTree(path + @"\Locked\Gone");
            ChangeRule(path + @"\Locked", security => security.AddAccessRule(denyReading));

            Assert.IsTrue(await service.RunRegistrySnapshot(CancellationToken.None));

            var root = @"HKEY_USERS\" + WindowsIdentity.GetCurrent().User + @"\" + path + @"\Locked\Gone";
            Assert.AreSequenceEqual([root, root + @"\Nested"], DeletedPaths(repository));
        }
        finally
        {
            ChangeRule(path + @"\Locked", security => security.RemoveAccessRule(denyReading));
            Registry.CurrentUser.DeleteSubKeyTree(path, false);
            DeleteDatabase(databasePath);
        }
    }

    private static void ChangeRule(string path, Action<RegistrySecurity> change)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree,
            RegistryRights.ReadPermissions | RegistryRights.ChangePermissions)!;
        var security = key.GetAccessControl(AccessControlSections.Access);
        change(security);
        key.SetAccessControl(security);
    }

    private static string[] DeletedPaths(BaselineRepository repository) =>
        [.. repository.PendingResults().Where(x => x.Change == ReconciliationChange.Deleted)
            .Select(x => x.OldPath!).Order(StringComparer.Ordinal)];

    internal static string DatabasePath() => Path.Combine(Path.GetTempPath(), $"winfimlog-db-{Guid.NewGuid():N}.db");

    internal static LiteDbContext Context(string databasePath) =>
        new(Options.Create(new LiteDbOptions { DatabasePath = databasePath }));

    internal static void DeleteDatabase(string databasePath)
    {
        File.Delete(databasePath);
        File.Delete(databasePath + "-log");
    }

    internal static SnapshotService Service(BaselineRepository repository, EffectiveSettings configuration,
        Func<string, SnapshotSourceState>? stateOf = null, IHealthReporter? health = null)
    {
        var settings = new Settings(configuration);
        return new SnapshotService(repository, settings, NullLogger<SnapshotService>.Instance, health ?? new NoHealth(),
            new SnapshotHealthState(), Options.Create(new RetentionOptions()), new NoTpm())
        { StateOf = stateOf ?? SnapshotSources.StateOf };
    }

    private sealed class NoTpm : ITpmBaselineIntegrity
    {
        public bool TryPrepare(out string reason) { reason = "UnavailableForTest"; return false; }

        public bool TrySeal(BaselineMetadata baseline, System.Collections.Generic.IReadOnlyCollection<BaselineMember> members,
            out string reason) { reason = "UnavailableForTest"; return false; }

        public bool TryVerify(BaselineMetadata baseline, System.Collections.Generic.IReadOnlyCollection<BaselineMember> members,
            out string reason) { reason = "UnavailableForTest"; return false; }
    }

    private sealed class NoHealth : IHealthReporter
    {
        public void CoverageGap(string source, string scope, string reason, long lostCount = 1)
        { }

        public void SinkFailure(string sink, string reason, int attempt)
        { }

        public void SourceRecovered(string source, string scope, string action)
        { }
    }
}
