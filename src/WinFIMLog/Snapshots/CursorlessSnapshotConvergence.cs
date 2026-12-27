using System;
using System.Collections.Generic;
using System.Linq;

namespace WinFIMLog.Snapshots
{
    /// <param name="StillChanging">Paths that differed at every check. Their last observation is a member.</param>
    internal sealed record SnapshotObservation(IReadOnlyList<BaselineMember> Members, IReadOnlyList<string> StillChanging);

    internal static class CursorlessSnapshotConvergence
    {
        internal const int Passes = 2;
        private const int Rechecks = 3;

        /// <summary>Scans everything in two ways and then checks only the items that differed.</summary>
        /// <remarks>
        /// A scan can take longer than the time between two changes on a running host, so two scans may
        /// never be equal as a whole. An item that keeps changing is stored as it was last seen. It is
        /// compared like any other, so constant changes cannot hide it.
        /// </remarks>
        /// <param name="captureFirst">The first scan. It can list items that the second one cannot see.</param>
        /// <param name="captureSecond">The second scan. It gets the items of the first one by identity.</param>
        /// <param name="observe">Observes one path, or returns null if nothing is there.</param>
        /// <param name="wait">Waits before each check.</param>
        internal static SnapshotObservation Capture(Func<IReadOnlyList<BaselineMember>> captureFirst,
            Func<IReadOnlyDictionary<string, BaselineMember>, IReadOnlyList<BaselineMember>> captureSecond, Func<string, BaselineMember?> observe, Action wait)
        {
            var first = ByIdentity(captureFirst());
            var latest = ByIdentity(captureSecond(first));
            var differing = first.Values.Concat(latest.Values)
                .DistinctBy(x => x.Identity, StringComparer.OrdinalIgnoreCase)
                .Where(x => !SameEvidence(first.GetValueOrDefault(x.Identity), latest.GetValueOrDefault(x.Identity)))
                .ToDictionary(x => x.Identity, x => x.Path, StringComparer.OrdinalIgnoreCase);

            for (var check = 1; check <= Rechecks && differing.Count > 0; check++)
            {
                // The second scan can have seen an item only a moment ago, so also wait before the first check.
                wait();
                foreach (var (identity, path) in differing.ToArray())
                {
                    var current = observe(path);
                    if (SameEvidence(latest.GetValueOrDefault(identity), current))
                    {
                        differing.Remove(identity);
                    }

                    if (current is null)
                    {
                        latest.Remove(identity);
                    }
                    else
                    {
                        latest[identity] = current;
                    }
                }
            }

            return new SnapshotObservation([.. latest.Values],
                [.. differing.Where(x => latest.ContainsKey(x.Key)).Select(x => x.Value)]);
        }

        // Overlapping monitored folders list the same item more than once.
        private static Dictionary<string, BaselineMember> ByIdentity(IReadOnlyList<BaselineMember> members)
        {
            var result = new Dictionary<string, BaselineMember>(members.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var member in members)
            {
                result[member.Identity] = member;
            }

            return result;
        }

        private static bool SameEvidence(BaselineMember? left, BaselineMember? right) =>
            string.Equals(left?.Fingerprint, right?.Fingerprint, StringComparison.Ordinal);
    }
}
