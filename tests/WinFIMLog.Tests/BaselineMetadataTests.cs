using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Integrity;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class BaselineMetadataTests
{
    [TestMethod]
    public void Scan_records_size_and_read_only()
    {
        WithFile(path =>
        {
            File.WriteAllText(path, "12345");
            File.SetAttributes(path, FileAttributes.ReadOnly);

            var member = Scan(path);

            Assert.AreEqual(5, member.SizeBytes);
            Assert.IsTrue(member.IsReadOnly);
        });
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void Hiding_a_file_changes_its_fingerprint_and_its_change_time()
    {
        WithFile(path =>
        {
            File.WriteAllText(path, "content");
            var before = Scan(path);
            System.Threading.Thread.Sleep(50);

            File.SetAttributes(path, FileAttributes.Hidden);
            var after = Scan(path);

            Assert.IsTrue(after.IsHidden);
            Assert.AreNotEqual(before.Fingerprint, after.Fingerprint);
            Assert.IsTrue(after.ChangeTimeTicks > before.ChangeTimeTicks);
        });
    }

    [TestMethod]
    public void Hidden_and_read_only_are_compared()
    {
        var plain = new BaselineMember().Fingerprint;

        Assert.AreNotEqual(plain, new BaselineMember { IsHidden = true }.Fingerprint);
        Assert.AreNotEqual(plain, new BaselineMember { IsReadOnly = true }.Fingerprint);
        Assert.AreNotEqual(new BaselineMember { IsHidden = true }.Fingerprint, new BaselineMember { IsReadOnly = true }.Fingerprint);
    }

    [TestMethod]
    [DataRow(HashEvidenceState.SkippedBySizeCap, true)]
    [DataRow(HashEvidenceState.Hashed, false)]
    [DataRow(HashEvidenceState.Locked, false)]
    public void Size_is_compared_only_where_it_replaces_the_hash(HashEvidenceState state, bool expected)
    {
        var small = new BaselineMember { HashState = state, SizeBytes = 1 };
        var large = new BaselineMember { HashState = state, SizeBytes = 2 };

        Assert.AreEqual(expected, small.Fingerprint != large.Fingerprint);
    }

    [TestMethod]
    public void Change_time_is_recorded_but_is_not_a_difference() => Assert.AreEqual(
        new BaselineMember { ChangeTimeTicks = 1 }.Fingerprint, new BaselineMember { ChangeTimeTicks = 2 }.Fingerprint);

    [TestMethod]
    [DataRow(BaselineMetadata.FileSystemSchemaVersion, true)]
    [DataRow(1, false)]
    public void New_evidence_is_signed_and_older_signatures_stay_valid(int schemaVersion, bool signed)
    {
        var baseline = new BaselineMetadata { Id = "id", SchemaVersion = schemaVersion };
        byte[] Hash(BaselineMember member) => TpmBaselineIntegrity.ComputeManifestHash(baseline, [member]);
        var plain = Hash(new BaselineMember());

        foreach (var member in new[]
        {
            new BaselineMember { IsHidden = true }, new BaselineMember { IsReadOnly = true },
            new BaselineMember { SizeBytes = 1 }, new BaselineMember { ChangeTimeTicks = 1 }
        })
        {
            Assert.AreEqual(signed, !plain.SequenceEqual(Hash(member)));
        }
    }

    private static BaselineMember Scan(string path) => new FileSystemSnapshotSource(1).Capture([path]).Single();

    private static void WithFile(Action<string> test)
    {
        var path = Path.GetTempFileName();
        try
        {
            test(path);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }
}
