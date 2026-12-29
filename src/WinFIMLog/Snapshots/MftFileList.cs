using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Filesystem.Ntfs;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace WinFIMLog.Snapshots
{
    /// <summary>Lists files and folders from the Master File Table of an NTFS volume.</summary>
    /// <remarks>
    /// The table also contains items that Windows does not show in a folder, for example because
    /// listing the folder is denied. It is read from the disk, so the newest changes can be missing
    /// and deleted items can still be present. Every path must therefore be checked.
    /// </remarks>
    internal static class MftFileList
    {
        // Lower records belong to NTFS itself, such as $MFT and $LogFile.
        private const uint FirstUserRecord = 24;

        /// <summary>Returns the included paths below the roots, or null if the table cannot be read.</summary>
        internal static IReadOnlyList<string>? TryRead(string volume, IReadOnlyList<string> roots,
            Func<string, bool> hasExcludedExtension, Func<string, bool> isIncluded, ILogger logger, CancellationToken cancellationToken)
        {
            try
            {
                var drive = new DriveInfo(volume);
                if (!OperatingSystem.IsWindows() || !drive.IsReady || drive.DriveFormat != "NTFS")
                {
                    return null;
                }

                var started = Stopwatch.GetTimestamp();
                using var reader = new NtfsReader(drive, RetrieveMode.Minimal, VolumeReadConsistency.BestEffort,
                    ScanErrorMode.Tolerant, cancellationToken);
                var paths = new List<string>();
                foreach (var root in roots)
                {
                    // The reader knows only the name at this point, but can skip a file before it builds the path.
                    foreach (var node in reader.GetNodes(root, (name, _, _) => name is null || !hasExcludedExtension(name)))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (node.NodeIndex >= FirstUserRecord && IsUserPath(volume, node.FullName) && isIncluded(node.FullName))
                        {
                            paths.Add(node.FullName);
                        }
                    }
                }

                logger.LogInformation(
                    "Read {Count} monitored paths from the NTFS file table of {Volume} in {Seconds:F1} seconds. {Skipped} records could not be read.",
                    paths.Count, volume, Stopwatch.GetElapsedTime(started).TotalSeconds, reader.Skipped.Count);
                return paths;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception exception)
            {
                // Listing the folders gives a complete baseline as well, except for hidden items.
                logger.LogWarning(exception, "Could not read the NTFS file table of {Volume}. Its folders are listed instead.", volume);
                return null;
            }
        }

        // $Extend is a folder of NTFS itself. Its content has ordinary record numbers.
        internal static bool IsUserPath(string volume, string path) =>
            !path.StartsWith(Path.Combine(volume, @"$Extend\"), StringComparison.OrdinalIgnoreCase);
    }
}
