using System;
using System.Collections.Generic;
using System.Linq;
using WinFIMLog.Data;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Tests;

internal static class BaselineFindings
{
    /// <summary>Returns the snapshot findings that wait for the Event Log.</summary>
    internal static List<(ReconciliationChange Change, string? OldPath, string? NewPath)> Of(ILiteDbContext context) =>
        [.. context.EventOutbox.Find(x => x.RecordType == "BaselineFinding").OrderBy(x => x.Id, StringComparer.Ordinal)
            .Select(x => (x.Fields["Operation"] switch
            {
                "Created" => ReconciliationChange.Created,
                "Modified" => ReconciliationChange.Changed,
                "Deleted" => ReconciliationChange.Deleted,
                var other => throw new InvalidOperationException($"Unknown operation {other}")
            }, (string?)x.Fields["PreviousPath"], (string?)x.Fields["CurrentPath"]))];
}
