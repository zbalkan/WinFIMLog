using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class FileSystemSnapshotSourceTests
{
    [TestMethod]
    public void Capture_applies_exclusions_and_prunes_excluded_directories()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-scope-");
        try
        {
            var included = Path.Combine(root.FullName, "included.txt");
            var excludedExtension = Path.Combine(root.FullName, "volatile.log");
            var excludedDirectory = Directory.CreateDirectory(Path.Combine(root.FullName, "excluded"));
            var excludedChild = Path.Combine(excludedDirectory.FullName, "must-not-be-visited.txt");
            File.WriteAllText(included, "included");
            File.WriteAllText(excludedExtension, "excluded");
            File.WriteAllText(excludedChild, "excluded subtree");
            var evaluated = new List<string>();

            bool IsIncluded(string path)
            {
                evaluated.Add(path);
                return !path.EndsWith(".log", StringComparison.OrdinalIgnoreCase) &&
                    !path.StartsWith(excludedDirectory.FullName, StringComparison.OrdinalIgnoreCase);
            }

            var members = new FileSystemSnapshotSource(1, IsIncluded).Capture([root.FullName]);

            Assert.Contains(member => member.Path == included, members);
            Assert.DoesNotContain(member => member.Path == excludedExtension, members);
            Assert.DoesNotContain(member => member.Path == excludedDirectory.FullName, members);
            Assert.DoesNotContain(path => path == excludedChild, evaluated,
                "An excluded directory must prune traversal before its children are evaluated.");
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void The_content_of_a_folder_with_an_excluded_extension_is_captured()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-extension-");
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root.FullName, "hidden.log", "tools"));
            var program = Path.Combine(folder.FullName, "tool.exe");
            var log = Path.Combine(folder.FullName, "tool.log");
            File.WriteAllText(program, "program");
            File.WriteAllText(log, "log");

            var members = new FileSystemSnapshotSource(1, path => !path.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                .Capture([root.FullName]);

            Assert.AreSequenceEqual([root.FullName, folder.FullName, program], members.Select(member => member.Path).Order(StringComparer.Ordinal));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void Capture_records_reparse_point_without_traversing_target()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-root-");
        var target = Directory.CreateTempSubdirectory("winfimlog-target-");
        try
        {
            File.WriteAllText(Path.Combine(target.FullName, "outside.txt"), "evidence");
            var link = Path.Combine(root.FullName, "link");
            try { Directory.CreateSymbolicLink(link, target.FullName); }
            catch (Exception exception) when (exception is UnauthorizedAccessException or PlatformNotSupportedException)
            { Assert.Inconclusive($"Symbolic links unavailable: {exception.Message}"); return; }

            var members = new FileSystemSnapshotSource(1).Capture([root.FullName]);
            Assert.AreEqual(SnapshotNodeType.ReparsePoint, members.Single(x => x.Path == link).NodeType);
            Assert.DoesNotContain(x => x.Path.EndsWith("outside.txt", StringComparison.Ordinal), members);
        }
        finally { root.Delete(true); target.Delete(true); }
    }

    [TestMethod]
    public void Capture_uses_the_list_of_the_volume_and_checks_each_path()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-listed-");
        try
        {
            var listed = Path.Combine(root.FullName, "listed.txt");
            var excluded = Path.Combine(root.FullName, "excluded.txt");
            var gone = Path.Combine(root.FullName, "gone.txt");
            File.WriteAllText(listed, "listed");
            File.WriteAllText(excluded, "excluded");
            File.WriteAllText(Path.Combine(root.FullName, "not listed.txt"), "not listed");

            var members = new FileSystemSnapshotSource(1, path => path != excluded)
                .Capture([root.FullName], (_, _) => [listed, excluded, gone]);

            Assert.AreSequenceEqual([root.FullName, listed], members.Select(member => member.Path));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void Capture_lists_the_folders_of_a_volume_that_has_no_list()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-listed-");
        try
        {
            var file = Path.Combine(root.FullName, "file.txt");
            File.WriteAllText(file, "file");

            var members = new FileSystemSnapshotSource(1).Capture([root.FullName], (_, _) => null);

            Assert.AreSequenceEqual([root.FullName, file], members.Select(member => member.Path));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void A_known_path_that_now_leads_through_a_link_is_gone()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-root-");
        var target = Directory.CreateTempSubdirectory("winfimlog-target-");
        try
        {
            var folder = root.CreateSubdirectory("folder").FullName;
            var file = Path.Combine(folder, "file.txt");
            File.WriteAllText(file, "original");
            var source = new FileSystemSnapshotSource(1);
            Assert.AreEqual(file, source.CaptureKnown(file, [root.FullName])?.Path);

            Directory.Delete(folder, true);
            Assert.IsNull(source.CaptureKnown(file, [root.FullName]));

            File.WriteAllText(Path.Combine(target.FullName, "file.txt"), "other");
            try { Directory.CreateSymbolicLink(folder, target.FullName); }
            catch (Exception exception) when (exception is UnauthorizedAccessException or PlatformNotSupportedException)
            { Assert.Inconclusive($"Symbolic links unavailable: {exception.Message}"); return; }

            Assert.IsNull(source.CaptureKnown(file, [root.FullName]));
        }
        finally { root.Delete(true); target.Delete(true); }
    }

    [TestMethod]
    public void Capture_RecordsDirectoriesFilesAndHashEvidenceSeparately()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-snapshot-");
        try
        {
            var file = Path.Combine(root.FullName, "evidence.txt");
            File.WriteAllText(file, "persistent evidence");
            var members = new FileSystemSnapshotSource(1).Capture([root.FullName]);

            Assert.HasCount(2, members);
            Assert.AreEqual(SnapshotNodeType.Directory, members.Single(x => x.Path == root.FullName).NodeType);
            var evidence = members.Single(x => x.Path == file);
            Assert.AreEqual(SnapshotNodeType.File, evidence.NodeType);
            Assert.AreEqual(HashEvidenceState.Hashed, evidence.HashState);
            Assert.IsFalse(string.IsNullOrWhiteSpace(evidence.ContentHash));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void Capture_keeps_children_yielded_before_enumeration_failure()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-partial-");
        try
        {
            var child = Path.Combine(root.FullName, "evidence.txt");
            File.WriteAllText(child, "evidence");

            IEnumerable<string> Enumerate(string path)
            {
                if (path == root.FullName)
                {
                    yield return child;
                    throw new IOException("Synthetic late enumeration failure.");
                }
            }

            var members = new FileSystemSnapshotSource(1, _ => true, Enumerate).Capture([root.FullName]);

            Assert.Contains(member => member.Path == child, members);
            Assert.AreEqual(EvidenceAvailability.Failed,
                members.Single(member => member.Path == root.FullName).AclState);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void The_second_scan_reads_only_files_that_changed_after_the_first()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-second-");
        try
        {
            string[] files = [.. new[] { "same", "edited", "replaced" }.Select(name => Path.Combine(root.FullName, name))];
            foreach (var file in files) File.WriteAllText(file, "old");
            var first = new FileSystemSnapshotSource(1).Capture([root.FullName]).ToDictionary(x => x.Identity, StringComparer.OrdinalIgnoreCase);
            // A real file cannot have this hash, so it shows which files were not read again.
            foreach (var member in first.Values.Where(x => x.ContentHash is not null)) member.ContentHash = "first scan";

            // Windows counts file times in steps of some milliseconds.
            System.Threading.Thread.Sleep(50);
            File.WriteAllText(files[1], "new");
            // The change time also reveals a file with old times that takes the place of another.
            var other = Path.Combine(root.FullName, "other");
            File.WriteAllText(other, "new");
            File.SetLastWriteTimeUtc(other, File.GetLastWriteTimeUtc(files[2]));
            File.Move(other, files[2], overwrite: true);

            var second = new FileSystemSnapshotSource(1) { Earlier = first }.Capture([root.FullName]).ToDictionary(x => x.Path);

            Assert.AreEqual("first scan", second[files[0]].ContentHash);
            var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("new"u8));
            Assert.AreEqual(expected, second[files[1]].ContentHash);
            Assert.AreEqual(expected, second[files[2]].ContentHash);
        }
        finally { root.Delete(true); }
    }

    // Windows cannot always translate an account to its name, for example while the domain is unreachable.
    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void Permissions_are_stored_with_account_ids_instead_of_names()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-snapshot-");
        try
        {
            var file = new FileInfo(Path.Combine(root.FullName, "file.txt"));
            File.WriteAllText(file.FullName, "text");
            var security = file.GetAccessControl();
            var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
            security.AddAccessRule(new FileSystemAccessRule(everyone, FileSystemRights.Read, AccessControlType.Allow));
            file.SetAccessControl(security);

            var member = new FileSystemSnapshotSource(1).Capture([root.FullName]).Single(x => x.NodeType == SnapshotNodeType.File);

            var stored = new RawSecurityDescriptor(Convert.FromBase64String(member.AclEvidence), 0);
            Assert.AreEqual(security.GetOwner(typeof(SecurityIdentifier)), stored.Owner);
            Assert.IsTrue(stored.DiscretionaryAcl!.OfType<CommonAce>().Any(x => x.SecurityIdentifier == everyone));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void The_second_scan_keeps_the_new_spelling_of_a_path()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-snapshot-");
        try
        {
            var folder = Path.Combine(root.FullName, "folder");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "file.txt"), "text");
            var first = new FileSystemSnapshotSource(1).Capture([root.FullName]).ToDictionary(x => x.Identity, StringComparer.OrdinalIgnoreCase);
            // Renaming a folder does not change the files in it.
            Directory.Move(folder, Path.Combine(root.FullName, "FOLDER"));

            var second = new FileSystemSnapshotSource(1) { Earlier = first }.Capture([root.FullName]);

            Assert.AreEqual(Path.Combine(root.FullName, "FOLDER", "file.txt"), second.Single(x => x.NodeType == SnapshotNodeType.File).Path);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void A_file_that_a_program_has_open_for_writing_is_not_a_change()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-snapshot-");
        try
        {
            var path = Path.Combine(root.FullName, "file.txt");
            File.WriteAllText(path, "text");
            var closed = new FileSystemSnapshotSource(1).Capture([path]).Single();

            using var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            var open = new FileSystemSnapshotSource(1).Capture([path]).Single();

            Assert.AreEqual(1, closed.LinkCount);
            Assert.AreEqual(closed.Fingerprint, open.Fingerprint);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void The_second_scan_keeps_a_new_record_only_for_a_changed_file()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-snapshot-");
        try
        {
            var same = Path.Combine(root.FullName, "same.txt");
            var changed = Path.Combine(root.FullName, "changed.txt");
            File.WriteAllText(same, "text");
            File.WriteAllText(changed, "old");
            var first = new FileSystemSnapshotSource(1).Capture([root.FullName]).ToDictionary(x => x.Identity, StringComparer.OrdinalIgnoreCase);
            File.WriteAllText(changed, "a longer text");

            var second = new FileSystemSnapshotSource(1) { Earlier = first }.Capture([root.FullName]).ToDictionary(x => x.Path);

            // A drive can have a million files, and two records of each would need gigabytes.
            Assert.AreSame(first[FileSystemSnapshotSource.Normalise(same)], second[same]);
            Assert.AreNotSame(first[FileSystemSnapshotSource.Normalise(changed)], second[changed]);
            Assert.AreEqual(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("a longer text"u8)), second[changed].ContentHash);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void Capture_RecordsSizeCapAsEvidenceRatherThanEmptyHash()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-snapshot-");
        try
        {
            var file = Path.Combine(root.FullName, "large.bin");
            File.WriteAllBytes(file, [1]);
            var evidence = new FileSystemSnapshotSource(0).Capture([root.FullName]).Single(x => x.Path == file);
            Assert.AreEqual(HashEvidenceState.SkippedBySizeCap, evidence.HashState);
            Assert.IsNull(evidence.ContentHash);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void Fingerprint_distinguishes_node_attribute_evidence()
    {
        var ordinary = new BaselineMember { Identity = "a", IsSparse = false };
        var sparse = new BaselineMember { Identity = "a", IsSparse = true };
        Assert.AreNotEqual(ordinary.Fingerprint, sparse.Fingerprint);
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void Locked_file_has_an_explicit_hash_state_on_windows()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-lock-");
        var file = Path.Combine(root.FullName, "locked.txt");
        File.WriteAllText(file, "locked");
        try
        {
            using var locked = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var member = new FileSystemSnapshotSource(1).Capture([file]).Single();
            Assert.AreEqual(HashEvidenceState.Locked, member.HashState);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void Named_ads_is_listed_but_unnamed_stream_remains_the_content_hash()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-ads-");
        var file = Path.Combine(root.FullName, "streams.txt");
        try
        {
            File.WriteAllText(file, "unnamed");
            File.WriteAllText(file + ":evidence", "named");
            var member = new FileSystemSnapshotSource(1).Capture([file]).Single();
            Assert.Contains(name => name.Contains(":evidence:", StringComparison.OrdinalIgnoreCase), member.StreamNames);
            Assert.AreEqual(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("unnamed"))), member.ContentHash);
        }
        finally { root.Delete(true); }
    }
}
