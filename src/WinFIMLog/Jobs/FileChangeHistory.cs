using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using WinFIMLog.FIM;
using FileAuthor = WinFIMLog.Jobs.FileSystemEventAttributionMonitor.Attribution;

namespace WinFIMLog.Jobs
{
    /// <summary>What a program did to a file, as far as the kernel event shows it.</summary>
    [Flags]
    internal enum FileActions
    {
        /// <summary>The file was opened, which says little about who changed it.</summary>
        None = 0,
        Change = 1,
        Rename = 2,
        Delete = 4
    }

    /// <summary>Remembers which programs worked on each file, and finds the one behind a notification.</summary>
    /// <remarks>
    /// Windows reports a change of a file and the program that made it separately, so both are joined by
    /// path, kind of change and time. Several programs can work on the same file in quick succession.
    /// </remarks>
    internal sealed class FileChangeHistory
    {
        /// <summary>The longest time between a notification and its kernel event.</summary>
        internal static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

        /// <summary>A long queue of notifications can be handled this much later.</summary>
        internal static readonly TimeSpan Retention = TimeSpan.FromMinutes(10);

        // This process also writes for others: when Windows copies a file, and for programs on other hosts.
        private const int SystemProcess = 4;

        private const int MaximumEntriesPerFile = 16;

        private static readonly TimeSpan CleanupInterval = TimeSpan.FromMinutes(1);

        private readonly Dictionary<string, FileEntries> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly Lock _lock = new();
        private readonly HashSet<Entry> _used = [];
        private DateTimeOffset _cleanedAt;

        /// <summary>Whether a program that opens the file would add nothing to what is known.</summary>
        internal bool IsKnown(string path, DateTimeOffset now)
        {
            lock (_lock)
            {
                return _files.TryGetValue(path, out var entries) &&
                    entries.Exists(entry => now - entry.At <= Window &&
                        (entry.Actions != FileActions.None || entry.Author.Status == AttributionStatus.Attributed));
            }
        }

        internal void Record(string path, FileActions actions, FileAuthor author, DateTimeOffset now)
        {
            lock (_lock)
            {
                if ((now - _cleanedAt).Duration() > CleanupInterval)
                {
                    RemoveOld(now);
                    _cleanedAt = now;
                }

                if (!_files.TryGetValue(path, out var entries))
                {
                    _files[path] = entries = [];
                }

                // The writes of one program are one change. After its finding a new one begins.
                if (entries.Count > 0 && entries[^1] is { Reported: false } last && !_used.Contains(last) &&
                    last.Author.IsSameProcess(author) && last.Actions != FileActions.None && actions != FileActions.None)
                {
                    last.Actions |= actions;
                    last.Author = author;
                    last.At = now;
                    return;
                }

                if (entries.TrueForAll(entry => entry.Reported))
                {
                    entries.ForgotUnreported = false;
                }

                if (entries.Count == MaximumEntriesPerFile)
                {
                    // A finding must not claim to be certain when one of its candidates was forgotten.
                    entries.ForgotUnreported |= !entries[0].Reported;
                    entries.RemoveAt(0);
                }

                entries.Add(new Entry { Actions = actions, Author = author, Since = now, At = now });
            }
        }

        /// <summary>Finds who made the change of a notification.</summary>
        /// <param name="notifiedAt">When the notification arrived. Its handling can be much later.</param>
        /// <param name="confidence">
        /// High if only one program did such a thing, Low if the program is only the most likely one.
        /// </param>
        internal bool TryFind(string path, FileActions wanted, DateTimeOffset notifiedAt, out FileAuthor author,
            out string confidence, out string? doubt)
        {
            lock (_lock)
            {
                author = default;
                confidence = "None";
                doubt = null;
                var near = _files.TryGetValue(path, out var entries)
                    ? entries.FindAll(entry => entry.Since - Window <= notifiedAt && notifiedAt <= entry.At + Window) : [];
                if (near.Count == 0)
                {
                    return false;
                }

                var matching = near.FindAll(entry => (entry.Actions & wanted) != 0 && !entry.Reported);
                _used.UnionWith(matching);
                var changes = matching.FindAll(entry => entry.Author.ProcessID != SystemProcess);
                if (changes.Count == 0)
                {
                    author = (near.FindLast(entry => entry.Actions != FileActions.None && entry.Author.ProcessID != SystemProcess) ??
                        near.FindLast(entry => entry.Actions != FileActions.None) ?? near[^1]).Author;
                    confidence = "Low";
                    doubt = matching.Count > 0 ? "WrittenBySystem" : "NoMatchingFileEvent";
                }
                else
                {
                    author = changes[^1].Author;
                    var programs = changes.Select(entry => entry.Author).DistinctBy(item => (item.ProcessID, item.ProcessStartedAt))
                        .Select(item => string.Create(CultureInfo.InvariantCulture, $"{item.ProcessName} ({item.ProcessID})")).ToList();
                    if (entries!.ForgotUnreported)
                    {
                        programs.Add("...");
                    }

                    // An attributed author can still carry a reason to doubt it.
                    doubt = programs.Count == 1 ? author.MissingReason : "SeveralProcesses: " + string.Join(", ", programs);
                    confidence = doubt is null ? "High" : "Low";
                }

                if (author.Status != AttributionStatus.Attributed)
                {
                    confidence = "None";
                    doubt = author.MissingReason;
                }

                return true;
            }
        }

        /// <summary>Marks the changes found since the last call as reported, so they don't explain later ones.</summary>
        /// <remarks>Notifications that are handled together can describe the same change.</remarks>
        internal void CompleteBatch()
        {
            lock (_lock)
            {
                foreach (var entry in _used)
                {
                    entry.Reported = true;
                }

                _used.Clear();
            }
        }

        private void RemoveOld(DateTimeOffset now)
        {
            foreach (var (path, entries) in _files)
            {
                entries.RemoveAll(entry => now - entry.At > Retention);
                if (entries.Count == 0)
                {
                    _files.Remove(path);
                }
            }
        }

        private sealed class FileEntries : List<Entry>
        {
            internal bool ForgotUnreported { get; set; }
        }

        private sealed class Entry
        {
            internal FileActions Actions { get; set; }
            internal DateTimeOffset At { get; set; }
            internal FileAuthor Author { get; set; }
            internal bool Reported { get; set; }
            internal DateTimeOffset Since { get; init; }
        }
    }
}
