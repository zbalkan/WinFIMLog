using System;
using System.Collections.Generic;
using System.Linq;
using WinFIMLog.Data;
using WinFIMLog.Events;
using WinFIMLog.Integrity;

namespace WinFIMLog.Snapshots
{
    /// <summary>Owns the baseline lifecycle and its atomic completion boundary.</summary>
    public sealed class BaselineRepository
    {
        private readonly ILiteDbContext context;
        private readonly ITpmBaselineIntegrity? integrity;

        public BaselineRepository(ILiteDbContext context, ITpmBaselineIntegrity? integrity = null)
        {
            this.context = context;
            this.integrity = integrity;
        }

        public BaselineMetadata Begin(BaselineSource source, string scopeHash, string sourceIdentity,
            int schemaVersion = 1, BaselineAlgorithm algorithm = BaselineAlgorithm.Sha256, string? startCursor = null)
        {
            var baseline = new BaselineMetadata
            {
                Source = source,
                ScopeHash = scopeHash,
                SourceIdentity = sourceIdentity,
                SchemaVersion = schemaVersion,
                Algorithm = algorithm,
                StartedAt = DateTimeOffset.UtcNow,
                Status = BaselineStatus.Building,
                StartCursor = startCursor
            };
            if (!context.ExecuteTransaction(() =>
            {
                SupersedeInapplicable(source, sourceIdentity, schemaVersion, algorithm);
                baseline.Sequence = context.Baselines.FindAll().Select(x => x.Sequence).DefaultIfEmpty().Max() + 1;
                context.Baselines.Insert(baseline);
            }))
            {
                throw new InvalidOperationException("Could not commit the baseline start transaction.");
            }

            return baseline;
        }

        /// <summary>Retains two complete generations and removes abandoned staging data.</summary>
        public void CompactAfterCompletion(BaselineMetadata completed, int generationsToKeep = 2)
        {
            // Only baselines of the same scope can be compared again. TPM and source-native baselines must
            // not evict one another because the native lineage is required when TPM signing later fails.
            var keep = context.Baselines.Find(x => x.Source == completed.Source &&
                    x.SourceIdentity == completed.SourceIdentity && x.SchemaVersion == completed.SchemaVersion &&
                    x.Status == BaselineStatus.Complete).ToList()
                .GroupBy(x => x.Algorithm)
                .SelectMany(group => group.OrderByDescending(x => x.Sequence)
                    .Take(Math.Max(1, generationsToKeep)))
                .Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var baseline in context.Baselines.Find(x => x.Source == completed.Source).ToList())
            {
                if (keep.Contains(baseline.Id))
                {
                    continue;
                }

                if (!context.ExecuteTransaction(() =>
                {
                    context.BaselineMembers.DeleteMany(x => x.BaselineId == baseline.Id);
                    context.Baselines.Delete(baseline.Id);
                }))
                {
                    throw new InvalidOperationException("Could not delete an old baseline.");
                }
            }
        }

        public BaselineMetadata? Find(string baselineId) => context.Baselines.FindById(baselineId);

        public BaselineMetadata? LatestComplete(BaselineSource source, string sourceIdentity,
                            int schemaVersion = 1, BaselineAlgorithm algorithm = BaselineAlgorithm.Sha256) =>
            context.Baselines.Query()
                .Where(x => x.Source == source && x.SourceIdentity == sourceIdentity && x.SchemaVersion == schemaVersion &&
                    x.Algorithm == algorithm && x.Status == BaselineStatus.Complete &&
                    x.Applicability == BaselineApplicability.Current)
                .ToList().OrderByDescending(x => x.Sequence).FirstOrDefault();

        /// <summary>
        ///     Reinstates the latest complete baseline for a fallback algorithm after a new TPM
        ///     baseline was started but could not be sealed. Begin supersedes incompatible
        ///     lineages eagerly, so this restores the previous comparable baseline before diffing.
        /// </summary>
        public void RestoreFallbackApplicability(BaselineMetadata fallback)
        {
            var previous = context.Baselines.Query()
                .Where(x => x.Id != fallback.Id && x.Source == fallback.Source &&
                    x.SourceIdentity == fallback.SourceIdentity && x.SchemaVersion == fallback.SchemaVersion &&
                    x.Algorithm == fallback.Algorithm && x.Status == BaselineStatus.Complete)
                .ToList().OrderByDescending(x => x.Sequence).FirstOrDefault();
            if (previous is null || previous.Applicability == BaselineApplicability.Current)
            {
                return;
            }

            previous.Applicability = BaselineApplicability.Current;
            if (!context.ExecuteTransaction(() => context.Baselines.Update(previous)))
            {
                throw new InvalidOperationException("Could not restore the fallback baseline applicability.");
            }
        }

        public void MarkInvalid(BaselineMetadata baseline, string reason)
        {
            baseline.Status = BaselineStatus.Invalid;
            baseline.InvalidReason = reason;
            if (!context.ExecuteTransaction(() => context.Baselines.Update(baseline)))
            {
                throw new InvalidOperationException("Could not commit invalid baseline state.");
            }
        }

        public IReadOnlyList<BaselineMember> Members(string baselineId)
        {
            var permissions = new SharedTexts();
            var members = new List<BaselineMember>();
            foreach (var member in context.BaselineMembers.Find(x => x.BaselineId == baselineId))
            {
                member.AclEvidence = permissions.Share(member.AclEvidence);
                members.Add(member);
            }

            return members;
        }

        /// <summary>Loads and verifies the baseline that a new one is compared with, or returns null if there is none.</summary>
        public PreviousBaseline? Previous(BaselineMetadata baseline)
        {
            var previous = LatestComplete(baseline.Source, baseline.SourceIdentity, baseline.SchemaVersion, baseline.Algorithm);
            if (previous is null)
            {
                return null;
            }

            var members = Members(previous.Id);
            if (integrity is not null && !integrity.TryVerify(previous, members, out var reason))
            {
                throw new InvalidOperationException($"The prior baseline {previous.Id} failed TPM integrity verification: {reason}");
            }

            return new PreviousBaseline(previous, members);
        }

        /// <param name="previous">The result of <see cref="Previous"/>. A large baseline should be loaded only once.</param>
        /// <param name="firstSeen">Drives or registry hives whose items are new to the comparison and not findings.</param>
        public IReadOnlyList<ReconciliationResult> ReconcileAndComplete(BaselineMetadata baseline, IEnumerable<BaselineMember> members,
            PreviousBaseline? previous, IReadOnlySet<string>? firstSeen = null)
        {
            if (baseline.Status != BaselineStatus.Building)
            {
                throw new InvalidOperationException("Only a building baseline can be completed.");
            }

            var materialised = members.ToList();
            if (materialised.DistinctBy(x => x.Identity, StringComparer.OrdinalIgnoreCase).Count() != materialised.Count)
            {
                throw new InvalidOperationException("A baseline cannot contain duplicate identities.");
            }

            var results = Diff(baseline.Id, previous, materialised, firstSeen);
            baseline.Status = BaselineStatus.Reconciling;
            if (!context.ExecuteTransaction(() => context.Baselines.Update(baseline)))
            {
                throw new InvalidOperationException("Could not commit baseline reconciliation state.");
            }

            // Stage members in bounded transactions so a large scan cannot monopolise
            // the single embedded writer. Only the final promotion makes them authoritative.
            foreach (var chunk in materialised.Chunk(500))
            {
                if (!context.ExecuteTransaction(() =>
                {
                    foreach (var member in chunk)
                    {
                        member.BaselineId = baseline.Id;
                        context.BaselineMembers.Insert(member);
                    }
                }))
                {
                    throw new InvalidOperationException("A baseline staging transaction did not commit.");
                }
            }

            // The findings are stored with the completion, because the next snapshot is compared with this one.
            new EventOutboxRepository(context).EnqueueBatch(() =>
            {
                baseline.ItemCount = materialised.Count;
                baseline.CompletedAt = DateTimeOffset.UtcNow;
                baseline.Status = BaselineStatus.Complete;
                context.Baselines.Update(baseline);
                return results.Select(result => (FindingEventFactory.Baseline(baseline, result), false));
            });

            return results;
        }

        private static ReconciliationResult Result(string baselineId, string identity, ReconciliationChange change, string? oldPath,
            string? newPath, DateTimeOffset when) => new()
            {
                BaselineId = baselineId,
                Identity = identity,
                Change = change,
                OldPath = oldPath,
                NewPath = newPath,
                DetectedAt = when
            };

        private static List<ReconciliationResult> Diff(string baselineId, PreviousBaseline? previous, List<BaselineMember> current,
            IReadOnlySet<string>? firstSeen)
        {
            if (previous is null)
            {
                return [];
            }

            var before = previous.Members.ToDictionary(x => x.Identity, StringComparer.OrdinalIgnoreCase);
            var after = current.ToDictionary(x => x.Identity, StringComparer.OrdinalIgnoreCase);
            var now = DateTimeOffset.UtcNow;
            var output = new List<ReconciliationResult>();
            foreach (var pair in after)
            {
                if (!before.TryGetValue(pair.Key, out var old))
                {
                    if (firstSeen?.Contains(SnapshotSources.Of(pair.Value.Path)) == true)
                    {
                        continue;
                    }

                    output.Add(Result(baselineId, pair.Key, ReconciliationChange.Created, null, pair.Value.Path, now));
                }
                else if (!string.Equals(old.Fingerprint, pair.Value.Fingerprint, StringComparison.Ordinal))
                {
                    output.Add(Result(baselineId, pair.Key, ReconciliationChange.Changed, old.Path, pair.Value.Path, now));
                }
            }
            foreach (var pair in before.Where(x => !after.ContainsKey(x.Key)))
            {
                output.Add(Result(baselineId, pair.Key, ReconciliationChange.Deleted, pair.Value.Path, null, now));
            }

            return output;
        }

        private void SupersedeInapplicable(BaselineSource source, string identity,
            int schema, BaselineAlgorithm algorithm)
        {
            foreach (var item in context.Baselines.Find(x => x.Source == source && x.Status == BaselineStatus.Complete).ToList())
            {
                if (item.SourceIdentity == identity && item.SchemaVersion == schema && item.Algorithm == algorithm)
                {
                    continue;
                }

                item.Applicability = BaselineApplicability.Superseded;
                context.Baselines.Update(item);
            }
        }
    }

    /// <summary>The baseline that a new one is compared with.</summary>
    public sealed record PreviousBaseline(BaselineMetadata Baseline, IReadOnlyList<BaselineMember> Members);
}
