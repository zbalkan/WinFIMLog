using System;
using System.IO;
using System.Linq;
using LiteDB;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Data;
using WinFIMLog.Integrity;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class BaselineRepositoryTests
{
    private LiteDbContext context = null!;
    private string databasePath = null!;
    private BaselineRepository repository = null!;

    [TestMethod]
    public void Applicability_change_supersedes_but_preserves_old_complete_baseline()
    {
        var old = repository.Begin(BaselineSource.Registry, "scope", "old-keys", algorithm: BaselineAlgorithm.RegistryV2);
        repository.ReconcileAndComplete(old, [Member("A", "one")]);

        _ = repository.Begin(BaselineSource.Registry, "scope", "new-keys", algorithm: BaselineAlgorithm.RegistryV2);

        var historical = context.Baselines.FindById(new BsonValue(old.Id));
        Assert.AreEqual(BaselineStatus.Complete, historical.Status);
        Assert.AreEqual(BaselineApplicability.Superseded, historical.Applicability);
        Assert.IsNull(repository.LatestComplete(BaselineSource.Registry, "old-keys", algorithm: BaselineAlgorithm.RegistryV2));
    }

    [TestMethod]
    public void A_stored_member_has_each_evidence_once()
    {
        var baseline = repository.Begin(BaselineSource.FileSystem, "scope", "volume");
        var member = Member("A", "one");
        member.AclEvidence = "the only permissions";
        repository.ReconcileAndComplete(baseline, [member]);

        var stored = BsonMapper.Global.ToDocument(repository.Members(baseline.Id).Single());

        Assert.HasCount(1, stored.Values.Where(value => value.IsString && value.AsString.Contains("the only permissions")).ToList());
        Assert.AreEqual(member.Fingerprint, repository.Members(baseline.Id).Single().Fingerprint);
    }

    [TestMethod]
    public void Loaded_members_with_the_same_permissions_share_one_text()
    {
        var baseline = repository.Begin(BaselineSource.FileSystem, "scope", "volume");
        var members = new[] { Member("A", "one"), Member("B", "two") };
        foreach (var member in members)
        {
            member.AclEvidence = "the same permissions";
        }

        repository.ReconcileAndComplete(baseline, members);

        var loaded = repository.Members(baseline.Id);
        Assert.AreEqual("the same permissions", loaded[0].AclEvidence);
        Assert.AreSame(loaded[0].AclEvidence, loaded[1].AclEvidence);
    }

    // Registry value names, stream names and account names can start or end with a space.
    [TestMethod]
    [DataRow(@"KEY\VALUE ", "acl", "stream")]
    [DataRow(@"KEY\VALUE", "acl ", "stream")]
    [DataRow(@"KEY\VALUE", "acl", " stream ")]
    public void An_unchanged_item_with_outer_spaces_is_not_a_finding(string identity, string acl, string stream)
    {
        BaselineMember Item()
        {
            var item = Member(identity, "hash");
            item.AclEvidence = acl;
            item.StreamNames = [stream];
            return item;
        }

        repository.ReconcileAndComplete(repository.Begin(BaselineSource.FileSystem, "scope", "volume"), [Item()]);

        Assert.IsEmpty(repository.ReconcileAndComplete(repository.Begin(BaselineSource.FileSystem, "scope", "volume"), [Item()]));
    }

    [TestMethod]
    [DataRow(1100, (int)'a', DisplayName = "long path")]
    [DataRow(1, 0xD800, DisplayName = "invalid Unicode")]
    public void A_name_that_Windows_allows_does_not_prevent_a_baseline(int length, int character)
    {
        BaselineMember[] Items() => [Member(@"C:\" + new string((char)character, length), "hash")];
        repository.ReconcileAndComplete(repository.Begin(BaselineSource.FileSystem, "scope", "volume"), Items());

        Assert.IsEmpty(repository.ReconcileAndComplete(repository.Begin(BaselineSource.FileSystem, "scope", "volume"), Items()),
            "The unchanged item was not found again.");
    }

    [TestMethod]
    public void A_registry_value_above_the_record_limit_is_compared_without_storing_its_data()
    {
        BaselineMember[] Items(byte last)
        {
            var data = new byte[17 * 1024 * 1024];
            data[^1] = last;
            var item = Member(@"VALUE|HKLM\LARGE", string.Empty);
            RegistrySnapshotSource.SetData(item, data);
            return [item];
        }

        repository.ReconcileAndComplete(repository.Begin(BaselineSource.Registry, "scope", "hive"), Items(0));

        Assert.IsEmpty(repository.ReconcileAndComplete(repository.Begin(BaselineSource.Registry, "scope", "hive"), Items(0)));
        Assert.HasCount(1, repository.ReconcileAndComplete(repository.Begin(BaselineSource.Registry, "scope", "hive"), Items(1)));
    }

    [TestCleanup]
    public void Cleanup()
    {
        context.Dispose();
        if (File.Exists(databasePath))
        {
            File.Delete(databasePath);
        }

        if (File.Exists(databasePath + "-log"))
        {
            File.Delete(databasePath + "-log");
        }
    }

    [TestMethod]
    public void After_a_clock_that_was_set_back_the_newest_baseline_still_counts()
    {
        var ahead = repository.Begin(BaselineSource.FileSystem, "scope", "volume");
        repository.ReconcileAndComplete(ahead, [Member("A", "one")]);
        ahead.CompletedAt = DateTimeOffset.UtcNow.AddDays(1);
        context.Baselines.Update(ahead);
        var newest = repository.Begin(BaselineSource.FileSystem, "scope", "volume");
        repository.ReconcileAndComplete(newest, [Member("A", "two")]);

        repository.CompactAfterCompletion(newest, 1);

        Assert.AreEqual(newest.Id, repository.LatestComplete(BaselineSource.FileSystem, "volume")!.Id);
        var next = repository.Begin(BaselineSource.FileSystem, "scope", "volume");
        Assert.IsEmpty(repository.ReconcileAndComplete(next, [Member("A", "two")]));
    }

    [TestMethod]
    public void Compaction_bounds_complete_baseline_generations()
    {
        for (var generation = 0; generation < 5; generation++)
        {
            var baseline = repository.Begin(BaselineSource.FileSystem, "scope", "volume");
            repository.ReconcileAndComplete(baseline, [Member("A", $"hash-{generation}")]);
            repository.CompactAfterCompletion(baseline, generationsToKeep: 2);
        }

        Assert.AreEqual(2, context.Baselines.Count());
        Assert.AreEqual(2, context.BaselineMembers.Count());
        Assert.IsTrue(context.Baselines.FindAll().All(x => x.Status == BaselineStatus.Complete));
    }

    [TestMethod]
    public void Complete_baseline_is_atomic_and_subsequent_diff_records_all_change_kinds()
    {
        var first = repository.Begin(BaselineSource.FileSystem, "scope", "volume");
        Assert.IsEmpty(repository.ReconcileAndComplete(first,
        [
            Member("A", "hash-a"),
            Member("B", "hash-b")
        ]));

        var second = repository.Begin(BaselineSource.FileSystem, "scope", "volume");
        var results = repository.ReconcileAndComplete(second,
        [
            Member("A", "hash-a2"),
            Member("C", "hash-c")
        ]);

        Assert.AreEqual(BaselineStatus.Complete, second.Status);
        Assert.AreEqual(2L, second.ItemCount);
        Assert.IsNotNull(second.CompletedAt);
        Assert.AreSequenceEqual(
            [ReconciliationChange.Changed, ReconciliationChange.Created, ReconciliationChange.Deleted], results
                .Select(x => x.Change), SequenceOrder.InAnyOrder);
        Assert.HasCount(2, repository.Members(second.Id));
        Assert.AreEqual(second.Id, repository.Find(second.Id)?.Id);
        Assert.HasCount(3, BaselineFindings.Of(context));
    }

    [TestMethod]
    public void A_baseline_is_not_complete_without_its_findings()
    {
        repository.ReconcileAndComplete(repository.Begin(BaselineSource.FileSystem, "scope", "volume"), [Member("A", "one")]);
        var failing = new EventOutboxTests.FailingCommitContext(context);
        var interrupted = new BaselineRepository(failing);
        var baseline = interrupted.Begin(BaselineSource.FileSystem, "scope", "volume");

        // The two transactions before the last one store the state and the items.
        failing.CommitsToSucceed = 2;
        failing.CommitsToFail = 1;
        Assert.Throws<InvalidOperationException>(() => interrupted.ReconcileAndComplete(baseline, [Member("A", "two")]));

        Assert.IsEmpty(BaselineFindings.Of(context));
        Assert.AreNotEqual(baseline.Id, repository.LatestComplete(BaselineSource.FileSystem, "volume")!.Id);

        repository.ReconcileAndComplete(repository.Begin(BaselineSource.FileSystem, "scope", "volume"), [Member("A", "two")]);
        Assert.AreEqual((ReconciliationChange.Changed, "A", "A"), BaselineFindings.Of(context).Single());
    }

    [TestMethod]
    public void Consistency_evidence_is_committed_with_complete_metadata()
    {
        var baseline = repository.Begin(BaselineSource.FileSystem, "scope", "volume");
        baseline.ConsistencyMethod = "CursorlessConsecutiveAgreement";
        baseline.ObservationPasses = 3;
        repository.ReconcileAndComplete(baseline, [Member("A", "hash")]);

        var persisted = context.Baselines.FindById(new BsonValue(baseline.Id));
        Assert.AreEqual("CursorlessConsecutiveAgreement", persisted.ConsistencyMethod);
        Assert.AreEqual(3, persisted.ObservationPasses);
    }

    [TestMethod]
    public void Prior_baseline_that_fails_tpm_verification_is_not_used_for_reconciliation()
    {
        var verifiedRepository = new BaselineRepository(context, new RejectingIntegrity());
        var first = verifiedRepository.Begin(BaselineSource.FileSystem, "scope", "volume");
        verifiedRepository.ReconcileAndComplete(first, [Member("A", "one")]);

        var second = verifiedRepository.Begin(BaselineSource.FileSystem, "scope", "volume");
        var exception = Assert.Throws<InvalidOperationException>(() =>
            verifiedRepository.ReconcileAndComplete(second, [Member("A", "two")]));

        StringAssert.Contains(exception.Message, "TPM integrity verification");
        Assert.AreEqual(BaselineStatus.Building, second.Status);
        Assert.IsEmpty(repository.Members(second.Id));
    }

    [TestMethod]
    public void Filesystem_tpm_signing_fallback_restores_prior_sha256_lineage()
    {
        AssertFallbackRestoresComparableLineage(BaselineSource.FileSystem, BaselineAlgorithm.Sha256);
    }

    [TestMethod]
    public void Registry_tpm_signing_fallback_restores_prior_registry_lineage()
    {
        AssertFallbackRestoresComparableLineage(BaselineSource.Registry, BaselineAlgorithm.RegistryV2);
    }

    [TestMethod]
    public void Compaction_retains_source_native_fallback_separately_from_tpm_lineage()
    {
        var fallback = repository.Begin(BaselineSource.FileSystem, "scope", "identity",
            algorithm: BaselineAlgorithm.Sha256);
        repository.ReconcileAndComplete(fallback, [Member("A", "one")]);

        for (var index = 0; index < 2; index++)
        {
            var tpm = repository.Begin(BaselineSource.FileSystem, "scope", "identity",
                algorithm: BaselineAlgorithm.TpmRsaPssSha256);
            repository.ReconcileAndComplete(tpm, [Member("A", $"tpm-{index}")]);
            repository.CompactAfterCompletion(tpm, generationsToKeep: 2);
        }

        Assert.IsNotNull(context.Baselines.FindById(fallback.Id));
        Assert.HasCount(1, repository.Members(fallback.Id));
    }

    [TestMethod]
    public void Duplicate_identity_cannot_be_published_as_complete()
    {
        var baseline = repository.Begin(BaselineSource.FileSystem, "scope", "volume");
        Assert.Throws<InvalidOperationException>(() => repository.ReconcileAndComplete(baseline,
            [Member("A", "one"), Member("a", "two")]));
        Assert.AreEqual(BaselineStatus.Building, context.Baselines.FindById(new BsonValue(baseline.Id)).Status);
    }

    [TestInitialize]
    public void Initialise()
    {
        databasePath = Path.Combine(Path.GetTempPath(), $"winfimlog-{Guid.NewGuid():N}.db");
        context = new LiteDbContext(Options.Create(new LiteDbOptions { DatabasePath = databasePath }));
        repository = new BaselineRepository(context);
    }

    [TestMethod]
    public void Interrupted_baseline_is_never_returned_as_complete()
    {
        var interrupted = repository.Begin(BaselineSource.FileSystem, "scope", "volume");
        repository.MarkInvalid(interrupted, "cancelled");

        Assert.AreEqual(BaselineStatus.Invalid, interrupted.Status);
        Assert.IsNull(repository.LatestComplete(BaselineSource.FileSystem, "volume"));
    }

    private void AssertFallbackRestoresComparableLineage(BaselineSource source, BaselineAlgorithm fallbackAlgorithm)
    {
        var first = repository.Begin(source, "scope", "identity", algorithm: fallbackAlgorithm);
        repository.ReconcileAndComplete(first, [Member("A", "one")]);

        var tpmCandidate = repository.Begin(source, "scope", "identity",
            algorithm: BaselineAlgorithm.TpmRsaPssSha256);
        Assert.IsNull(repository.LatestComplete(source, "identity", algorithm: fallbackAlgorithm));

        tpmCandidate.Algorithm = fallbackAlgorithm;
        repository.RestoreFallbackApplicability(tpmCandidate);
        var results = repository.ReconcileAndComplete(tpmCandidate, [Member("A", "two")]);

        Assert.HasCount(1, results);
        Assert.AreEqual(ReconciliationChange.Changed, results[0].Change);
    }

    private sealed class RejectingIntegrity : ITpmBaselineIntegrity
    {
        public bool TryPrepare(out string reason) { reason = "NotUsed"; return false; }

        public bool TrySeal(BaselineMetadata baseline, System.Collections.Generic.IReadOnlyCollection<BaselineMember> members,
            out string reason) { reason = "NotUsed"; return false; }

        public bool TryVerify(BaselineMetadata baseline, System.Collections.Generic.IReadOnlyCollection<BaselineMember> members,
            out string reason) { reason = "RejectedForTest"; return false; }
    }

    private static BaselineMember Member(string identity, string hash) => new()
    {
        Identity = identity,
        Path = identity,
        NodeType = SnapshotNodeType.File,
        ContentHash = hash,
        HashState = HashEvidenceState.Hashed,
        AclState = EvidenceAvailability.Available
    };
}
