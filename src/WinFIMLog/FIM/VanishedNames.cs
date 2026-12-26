using System;
using System.Collections.Generic;
using System.Globalization;

namespace WinFIMLog.FIM
{
    /// <summary>A name that a file no longer has.</summary>
    /// <param name="Appeared">When the file got the name, or null if that happened before the first entry.</param>
    internal sealed record VanishedName(string Path, bool IsFolder, DateTimeOffset? Appeared, DateTimeOffset Vanished);

    /// <summary>Finds the names that disappeared from a volume: deleted, renamed or moved away.</summary>
    /// <remarks>A snapshot finds what is still there, so only these names need the change journal.</remarks>
    internal static class VanishedNames
    {
        /// <param name="entries">The journal entries in their order.</param>
        /// <param name="drive">The drive that the paths start with, such as <c>C:</c>.</param>
        /// <param name="find">Returns the current folder and name of an existing file.</param>
        /// <param name="unknown">The number of names whose folder could not be found.</param>
        internal static List<VanishedName> Find(IEnumerable<JournalEntry> entries, string drive,
            Func<ulong, (ulong Folder, string Name)?> find, out int unknown)
        {
            var steps = Steps(entries);
            var paths = new FolderPaths(drive, find);
            var names = new List<VanishedName>();
            unknown = 0;

            // A folder can have been renamed or deleted later. Going back from now gives the path at the time.
            for (var index = steps.Count - 1; index >= 0; index--)
            {
                var (entry, appeared) = steps[index];
                if (paths.Get(entry.Folder) is { } folder)
                {
                    names.Add(new VanishedName($@"{folder}\{entry.Name}", entry.IsFolder, appeared, entry.Time));
                }
                else if (!IsBeingDeleted(entry))
                {
                    unknown++;
                }

                if (entry.IsFolder)
                {
                    paths.Restore(entry);
                }
            }

            names.Reverse();
            return names;
        }

        // Windows first moves a deleted file to a hidden folder of NTFS, where its name starts with its
        // number. The file has already lost its own name then.
        private static bool IsBeingDeleted(JournalEntry entry) =>
            entry.Name.StartsWith(entry.File.ToString("X16", CultureInfo.InvariantCulture), StringComparison.Ordinal);

        // An entry repeats the earlier reasons while the file stays open, so a name counts once.
        private static List<(JournalEntry Entry, DateTimeOffset? Appeared)> Steps(IEnumerable<JournalEntry> entries)
        {
            var steps = new List<(JournalEntry, DateTimeOffset?)>();
            var present = new Dictionary<ulong, DateTimeOffset>();
            var deleted = new HashSet<ulong>();
            foreach (var entry in entries)
            {
                if (deleted.Contains(entry.File))
                {
                    continue;
                }

                if ((entry.Reason & (JournalEntry.Deleted | JournalEntry.OldName)) != 0)
                {
                    steps.Add((entry, present.Remove(entry.File, out var appeared) ? appeared : null));
                    if ((entry.Reason & JournalEntry.Deleted) != 0)
                    {
                        deleted.Add(entry.File);
                    }
                }
                else
                {
                    present.TryAdd(entry.File, entry.Time);
                }
            }

            return steps;
        }

        private sealed class FolderPaths(string drive, Func<ulong, (ulong Folder, string Name)?> find)
        {
            private const ulong RootRecord = 5;
            private const ulong RecordMask = 0xFFFFFFFFFFFF;

            private readonly Dictionary<ulong, (ulong Folder, string Name)?> folders = [];
            private readonly Dictionary<ulong, string?> paths = [];

            internal string? Get(ulong folder)
            {
                if ((folder & RecordMask) == RootRecord)
                {
                    return drive;
                }

                if (paths.TryGetValue(folder, out var path))
                {
                    return path;
                }

                if (!folders.TryGetValue(folder, out var item))
                {
                    folders[folder] = item = find(folder);
                }

                path = item is { } value && Get(value.Folder) is { } parent ? $@"{parent}\{value.Name}" : null;
                paths[folder] = path;
                return path;
            }

            internal void Restore(JournalEntry entry)
            {
                folders[entry.File] = (entry.Folder, entry.Name);
                paths.Clear();
            }
        }
    }
}
