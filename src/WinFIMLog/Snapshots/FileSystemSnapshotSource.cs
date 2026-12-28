using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using WinFIMLog.Configuration;
using WinFIMLog.FIM;
using WinFIMLog.IO.Security;

namespace WinFIMLog.Snapshots
{
    /// <summary>Portable enumerator for Tier 0 filesystem evidence.</summary>
    public sealed class FileSystemSnapshotSource
    {
        private readonly Func<string, IEnumerable<string>> enumerateChildren;
        private readonly long hashSizeLimit;
        private readonly Func<string, bool> isIncluded;
        private readonly SharedTexts permissions = new();

        public FileSystemSnapshotSource(int hashLimitMb, Func<string, bool>? isIncluded = null)
        {
            hashSizeLimit = hashLimitMb * 1024L * 1024L;
            this.isIncluded = isIncluded ?? (_ => true);
            enumerateChildren = Directory.EnumerateFileSystemEntries;
        }

        internal FileSystemSnapshotSource(int hashLimitMb, Func<string, bool> isIncluded,
            Func<string, IEnumerable<string>> enumerateChildren) : this(hashLimitMb, isIncluded) =>
            this.enumerateChildren = enumerateChildren;

        /// <summary>The items that another scan of the same snapshot found a moment ago.</summary>
        /// <remarks>
        /// A file with the same size and NTFS change time is not read again. This can miss a change by a
        /// program that keeps the file open or forges that time. The next snapshot reads every file again.
        /// </remarks>
        internal IReadOnlyDictionary<string, BaselineMember>? Earlier { get; init; }

        public IReadOnlyList<BaselineMember> Capture(IEnumerable<string> roots, CancellationToken cancellationToken = default)
        {
            var output = new List<BaselineMember>();
            foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                CaptureTree(root, output, cancellationToken);
            }

            return output;
        }

        /// <summary>Captures the items that a volume lists itself, or lists the folders of a volume that cannot.</summary>
        /// <param name="listVolume">Returns the paths below the given roots of a volume, or null.</param>
        internal IReadOnlyList<BaselineMember> Capture(IEnumerable<string> roots,
            Func<string, IReadOnlyList<string>, IReadOnlyList<string>?> listVolume, CancellationToken cancellationToken = default)
        {
            var output = new List<BaselineMember>();
            foreach (var volume in roots.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)
                .GroupBy(root => Path.GetPathRoot(root)!, StringComparer.OrdinalIgnoreCase))
            {
                string[] volumeRoots = [.. volume];
                if (listVolume(volume.Key, volumeRoots) is not { } paths)
                {
                    output.AddRange(Capture(volumeRoots, cancellationToken));
                    continue;
                }

                foreach (var path in volumeRoots.Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    // The second scan lists the folders and records those that it cannot list.
                    CaptureNode(path, output, pending: null, cancellationToken, listFolder: false);
                }
            }

            return output;
        }

        /// <summary>Captures one item without its children, or null if it is gone or excluded.</summary>
        internal BaselineMember? CaptureItem(string path, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var output = new List<BaselineMember>(1);
            CaptureNode(path, output, pending: null, cancellationToken);
            return output.FirstOrDefault();
        }

        /// <summary>Captures an item of an earlier baseline that a scan did not list, or returns null if it is gone.</summary>
        /// <remarks>
        /// A file in a folder that cannot be listed can still be opened by its path. A path that now
        /// leads through a link is a different file, because scans do not follow links.
        /// </remarks>
        internal BaselineMember? CaptureKnown(string path, IEnumerable<string> roots,
            CancellationToken cancellationToken = default) =>
            roots.Any(root => PathScopeMatcher.IsWithin(root, path) && !IsBelowLink(root, path))
                ? CaptureItem(path, cancellationToken) : null;

        private static bool IsBelowLink(string root, string path)
        {
            for (var folder = Path.GetDirectoryName(path); folder is not null && PathScopeMatcher.IsWithin(root, folder);
                folder = Path.GetDirectoryName(folder))
            {
                try
                {
                    if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) return true;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Whether the item exists is decided when the item itself is captured.
                }
            }

            return false;
        }

        internal static string Normalise(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant();

        private void CaptureAcl(string path, BaselineMember member)
        {
            try { member.AclEvidence = permissions.Share(path.GetSecurityDescriptor()); member.AclState = EvidenceAvailability.Available; }
            catch (UnauthorizedAccessException) { member.AclState = EvidenceAvailability.AccessDenied; }
            catch (FileNotFoundException) { member.AclState = EvidenceAvailability.Vanished; }
            catch { member.AclState = EvidenceAvailability.Failed; }
        }

        private static string[] EnumerateStreamNames(string path) =>
            // The unnamed $DATA stream is represented by ContentHash. Named stream discovery is
            // available on Windows through FindFirstStreamW; an empty array means none observed.
            OperatingSystem.IsWindows() ? AlternateDataStreams.Enumerate(path) : [];

        private static BaselineMember Unavailable(string path, EvidenceAvailability state) => new()
        {
            Identity = Normalise(path),
            Path = Path.GetFullPath(path),
            NodeType = SnapshotNodeType.File,
            HashState = state == EvidenceAvailability.AccessDenied ? HashEvidenceState.AccessDenied : HashEvidenceState.Failed,
            AclState = state
        };

        private void CaptureHash(string path, BaselineMember member)
        {
            try
            {
                member.SizeBytes = new FileInfo(path).Length;
                if (member.SizeBytes > hashSizeLimit)
                { member.HashState = HashEvidenceState.SkippedBySizeCap; return; }
                if (Earlier?.GetValueOrDefault(member.Identity) is { HashState: HashEvidenceState.Hashed } earlier &&
                    member.ChangeTimeTicks is { } changed && earlier.ChangeTimeTicks == changed &&
                    earlier.SizeBytes == member.SizeBytes)
                {
                    member.ContentHash = earlier.ContentHash;
                    member.HashState = HashEvidenceState.Hashed;
                    return;
                }

                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                member.ContentHash = Convert.ToHexString(SHA256.HashData(stream));
                member.HashState = HashEvidenceState.Hashed;
            }
            catch (UnauthorizedAccessException) { member.HashState = HashEvidenceState.AccessDenied; }
            catch (FileNotFoundException) { member.HashState = HashEvidenceState.Vanished; }
            catch (IOException) { member.HashState = HashEvidenceState.Locked; }
            catch { member.HashState = HashEvidenceState.Failed; }
        }

        /// <summary>Captures a tree with iterative depth-first traversal.</summary>
        /// <remarks>
        /// An explicit stack avoids call-stack exhaustion on deeply nested trees. Children are
        /// streamed onto it rather than materialized as an array so wide directories do not cause
        /// large temporary allocations and already-yielded children survive late enumeration errors.
        /// </remarks>
        private void CaptureTree(string root, List<BaselineMember> output, CancellationToken cancellationToken)
        {
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CaptureNode(pending.Pop(), output, pending, cancellationToken);
            }
        }

        /// <summary>Adds the children of a folder that is excluded only because its name ends like an excluded file.</summary>
        /// <remarks>An excluded folder prunes its entire subtree. Its children are not listed.</remarks>
        private void AddContentOfExcluded(string path, Stack<string> pending, CancellationToken cancellationToken)
        {
            if (!isIncluded(Path.Combine(path, "content"))) return;

            try
            {
                var attributes = File.GetAttributes(path);
                if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint)) return;
                foreach (var child in enumerateChildren(path))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    pending.Push(child);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The item is gone or cannot be listed, and an excluded item is not evidence itself.
            }
        }

        private void CaptureNode(string path, List<BaselineMember> output, Stack<string>? pending,
            CancellationToken cancellationToken, bool listFolder = true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Capture and notification admission use exactly the same effective-scope predicate.
            if (!isIncluded(path))
            {
                if (pending is not null) AddContentOfExcluded(path, pending, cancellationToken);
                return;
            }

            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            catch (UnauthorizedAccessException) { output.Add(Unavailable(path, EvidenceAvailability.AccessDenied)); return; }
            catch { output.Add(Unavailable(path, EvidenceAvailability.Failed)); return; }

            var reparse = attributes.HasFlag(FileAttributes.ReparsePoint);
            var directory = attributes.HasFlag(FileAttributes.Directory);
            var member = new BaselineMember
            {
                Identity = Normalise(path),
                Path = Path.GetFullPath(path),
                NodeType = reparse ? SnapshotNodeType.ReparsePoint : directory ? SnapshotNodeType.Directory : SnapshotNodeType.File,
                HashState = directory || reparse ? HashEvidenceState.NotApplicable : HashEvidenceState.Failed,
                StreamNames = directory || reparse ? [] : EnumerateStreamNames(path),
                IsSystem = attributes.HasFlag(FileAttributes.System),
                IsSparse = attributes.HasFlag(FileAttributes.SparseFile),
                IsTemporary = attributes.HasFlag(FileAttributes.Temporary),
                IsOffline = attributes.HasFlag(FileAttributes.Offline),
                IsHidden = attributes.HasFlag(FileAttributes.Hidden),
                IsReadOnly = attributes.HasFlag(FileAttributes.ReadOnly),
                ChangeTimeTicks = FileChangeTime.TryGet(path)?.UtcTicks,
                LinkCount = !directory && !reparse ? FileLinkCount.TryGet(path) : null
            };
            CaptureAcl(path, member);
            if (!directory && !reparse)
            {
                CaptureHash(path, member);
            }

            // Most files are the same in both scans, so the second one does not keep another copy.
            var earlier = directory ? null : Earlier?.GetValueOrDefault(member.Identity);
            output.Add(earlier is not null && earlier.Path == member.Path && earlier.ChangeTimeTicks == member.ChangeTimeTicks &&
                earlier.SizeBytes == member.SizeBytes && earlier.Fingerprint == member.Fingerprint ? earlier : member);

            // Reparse points are evidence nodes, never traversal roots.
            if (!directory || reparse || !listFolder) return;

            try
            {
                // Baseline reconciliation is identity-based, so sibling visitation order is not
                // significant. Stream names to avoid a potentially large per-directory array.
                foreach (var child in enumerateChildren(path))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // A folder that cannot be listed is evidence, so it is also listed when only the
                    // folder itself is captured.
                    pending?.Push(child);
                }
            }
            catch (UnauthorizedAccessException) { member.AclState = EvidenceAvailability.AccessDenied; }
            catch (IOException) { member.AclState = EvidenceAvailability.Failed; }
        }
    }
}
