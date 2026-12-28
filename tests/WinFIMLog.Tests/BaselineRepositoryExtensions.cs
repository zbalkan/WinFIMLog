using System.Collections.Generic;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Tests;

internal static class BaselineRepositoryExtensions
{
    /// <summary>Completes a baseline in the way the service does: compared with the previous one.</summary>
    internal static IReadOnlyList<ReconciliationResult> ReconcileAndComplete(this BaselineRepository repository,
        BaselineMetadata baseline, IEnumerable<BaselineMember> members) =>
        repository.ReconcileAndComplete(baseline, members, repository.Previous(baseline));
}
