using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using WinFIMLog.IO.Security;

namespace WinFIMLog.Snapshots
{
    /// <summary>Enumerates configured registry subtrees without relying on ETW state.</summary>
    public sealed class RegistrySnapshotSource
    {
        private readonly Func<string, bool> isIncluded;
        private readonly SharedTexts permissions = new();

        public RegistrySnapshotSource(Func<string, bool>? isIncluded = null) =>
            this.isIncluded = isIncluded ?? (_ => true);

        public static IReadOnlyList<string> ResolveRoots(IEnumerable<string> roots) =>
            RemoveOverlappingRoots(ExpandCurrentUserRoots(roots));

        public IReadOnlyList<BaselineMember> Capture(IEnumerable<string> roots)
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("Registry snapshots require Windows.");
            }

            return CaptureResolved(ResolveRoots(roots));
        }

        public IReadOnlyList<BaselineMember> CaptureResolved(IEnumerable<string> resolvedRoots)
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("Registry snapshots require Windows.");
            }

            var members = new List<BaselineMember>();
            foreach (var root in RemoveOverlappingRoots(resolvedRoots))
            {
                CaptureRoot(root, members);
            }

            return members;
        }

        /// <summary>Captures an item of an earlier baseline that a scan did not list, or returns null if it is gone.</summary>
        /// <remarks>
        /// The content of a key that cannot be opened is unknown. A subkey can still be opened by its
        /// path, and a value is recorded as unavailable.
        /// </remarks>
        /// <param name="isKnownKey">Whether a path was a key in the earlier baseline.</param>
        internal BaselineMember? CaptureKnown(BaselineMember known, Func<string, bool> isKnownKey)
        {
            var keyPath = known.Path;
            if (known.NodeType == SnapshotNodeType.RegistryValue)
            {
                // A value name can contain backslashes.
                do
                {
                    var separator = keyPath.LastIndexOf('\\');
                    if (separator < 0) return null;
                    keyPath = keyPath[..separator];
                }
                while (!isKnownKey(keyPath));
            }

            var hiveEnd = keyPath.IndexOf('\\');
            using var hive = RegistryKey.OpenBaseKey(ParseHive(hiveEnd < 0 ? keyPath : keyPath[..hiveEnd]), RegistryView.Default);
            try
            {
                using var key = hive.OpenSubKey(hiveEnd < 0 ? string.Empty : keyPath[(hiveEnd + 1)..], false);
                if (key is null) return null;
                var keyMember = KeyMember(key, keyPath);
                if (known.NodeType == SnapshotNodeType.RegistryKey) return keyMember;

                var valueName = known.Path[(keyPath.Length + 1)..];
                return key.GetValueNames().Contains(valueName, StringComparer.OrdinalIgnoreCase)
                    ? ValueMember(key, keyMember, valueName) : null;
            }
            catch (Exception exception) when (IsAccessDenied(exception))
            { return Unavailable(known.Path, known.NodeType, EvidenceAvailability.AccessDenied); }
            catch { return Unavailable(known.Path, known.NodeType, EvidenceAvailability.Failed); }
        }

        internal static IEnumerable<string> ExpandCurrentUserRoots(IEnumerable<string> roots)
        {
            foreach (var root in roots)
            {
                const string prefix = "HKEY_CURRENT_USER";
                if (!root.Equals(prefix, StringComparison.OrdinalIgnoreCase) &&
                    !root.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase))
                { yield return root; continue; }

                if (!OperatingSystem.IsWindows())
                {
                    throw new PlatformNotSupportedException("Registry snapshots require Windows.");
                }

                var suffix = root.Length == prefix.Length ? string.Empty : root[prefix.Length..];
                foreach (var sid in Registry.Users.GetSubKeyNames()
                    .Where(name => name.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) &&
                                   !name.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase)))
                {
                    yield return "HKEY_USERS\\" + sid + suffix;
                }
            }
        }

        internal static string Identity(string path, SnapshotNodeType nodeType) =>
            (nodeType == SnapshotNodeType.RegistryValue ? "VALUE|" : "KEY|") + path.ToUpperInvariant();

        /// <summary>Removes roots already covered by a retained segment-delimited ancestor.</summary>
        /// <remarks>
        /// The hash set makes ancestor membership expected constant time for each path segment and
        /// preserves siblings such as SOFT and SOFTWARE. Do not replace this with an all-roots Any
        /// check, which makes root reconciliation quadratic.
        /// </remarks>
        internal static IReadOnlyList<string> RemoveOverlappingRoots(IEnumerable<string> roots)
        {
            var normalised = roots.Select(root => root.TrimEnd('\\'))
                .Where(root => root.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase).ToArray();
            var retained = new List<string>(normalised.Length);
            var retainedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in normalised)
            {
                var hasAncestor = false;
                for (var separator = root.IndexOf('\\'); separator >= 0;
                    separator = root.IndexOf('\\', separator + 1))
                {
                    if (retainedSet.Contains(root[..separator]))
                    {
                        hasAncestor = true;
                        break;
                    }
                }

                if (hasAncestor) continue;
                retained.Add(root);
                retainedSet.Add(root);
            }

            return retained;
        }

        private static RegistryHive ParseHive(string hive) => hive.ToUpperInvariant() switch
        {
            "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
            "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
            "HKEY_USERS" => RegistryHive.Users,
            "HKEY_CLASSES_ROOT" => RegistryHive.ClassesRoot,
            "HKEY_CURRENT_CONFIG" => RegistryHive.CurrentConfig,
            _ => throw new ArgumentException($"Unsupported registry hive: {hive}")
        };

        private static string[] Safe(Func<string[]> action)
        { try { return action(); } catch { return []; } }

        /// <summary>Stores the data of a value, or only its hash if it is long.</summary>
        /// <remarks>A value can have many megabytes, and the database refuses records above 16 MB.</remarks>
        internal static void SetData(BaselineMember member, byte[]? data)
        {
            const int longestStoredData = 4096;
            if (data is { Length: > longestStoredData })
            {
                member.ContentHash = Convert.ToHexString(SHA256.HashData(data));
                member.HashState = HashEvidenceState.Hashed;
                member.SizeBytes = data.Length;
            }
            else
            {
                member.RegistryValueData = data;
            }
        }

        private static byte[]? Serialise(object? value) => value switch
        { null => null, byte[] bytes => bytes, string[] strings => Encoding.UTF8.GetBytes(string.Join("\0", strings)), _ => Encoding.UTF8.GetBytes(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty) };

        private static BaselineMember Unavailable(string path, EvidenceAvailability state) =>
            Unavailable(path, SnapshotNodeType.RegistryKey, state);

        private static BaselineMember Unavailable(string path, SnapshotNodeType nodeType, EvidenceAvailability state) => new()
        {
            Identity = Identity(path, nodeType),
            Path = path,
            NodeType = nodeType,
            HashState = HashEvidenceState.NotApplicable,
            AclState = state
        };

        /// <summary>Captures a Registry subtree with iterative depth-first traversal.</summary>
        /// <remarks>
        /// Pending work stores paths rather than open RegistryKey handles. This keeps handle use
        /// constant with respect to sibling count while the explicit stack avoids recursion depth
        /// limits. Opening every child before pushing it can exhaust handles on wide keys.
        /// </remarks>
        private void CaptureKey(RegistryKey hive, string subKey, string path, List<BaselineMember> output)
        {
            var pending = new Stack<(string SubKey, string Path)>();
            pending.Push((subKey, path));
            while (pending.Count > 0)
            {
                var work = pending.Pop();
                try
                {
                    using var key = hive.OpenSubKey(work.SubKey, false);
                    if (key is not null)
                    {
                        CaptureKeyNode(key, work.SubKey, work.Path, output, pending);
                    }
                }
                catch (Exception exception) when (IsAccessDenied(exception))
                { output.Add(Unavailable(work.Path, EvidenceAvailability.AccessDenied)); }
                catch { output.Add(Unavailable(work.Path, EvidenceAvailability.Failed)); }
            }
        }

        private void CaptureKeyNode(RegistryKey key, string subKey, string path, List<BaselineMember> output,
            Stack<(string SubKey, string Path)> pending)
        {
            if (!isIncluded(path)) return;

            var keyMember = KeyMember(key, path);
            output.Add(keyMember);

            foreach (var valueName in Safe(key.GetValueNames))
            {
                if (!isIncluded(path + "\\" + valueName))
                {
                    continue;
                }

                output.Add(ValueMember(key, keyMember, valueName));
            }

            var childNames = Safe(key.GetSubKeyNames);
            for (var index = childNames.Length - 1; index >= 0; index--)
            {
                var childName = childNames[index];
                if (!isIncluded(path + "\\" + childName))
                {
                    continue;
                }

                pending.Push((subKey.Length == 0 ? childName : subKey + "\\" + childName,
                    path + "\\" + childName));
            }
        }

        private BaselineMember KeyMember(RegistryKey key, string path)
        {
            var member = new BaselineMember
            {
                Identity = Identity(path, SnapshotNodeType.RegistryKey),
                Path = path,
                NodeType = SnapshotNodeType.RegistryKey,
                HashState = HashEvidenceState.NotApplicable
            };
            try { member.AclEvidence = permissions.Share(key.GetSecurityDescriptor()); member.AclState = EvidenceAvailability.Available; }
            catch (Exception exception) when (IsAccessDenied(exception)) { member.AclState = EvidenceAvailability.AccessDenied; }
            catch { member.AclState = EvidenceAvailability.Failed; }
            return member;
        }

        private static BaselineMember ValueMember(RegistryKey key, BaselineMember keyMember, string valueName)
        {
            var path = keyMember.Path + "\\" + valueName;
            try
            {
                var value = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                var member = new BaselineMember
                {
                    Identity = Identity(path, SnapshotNodeType.RegistryValue),
                    Path = path,
                    NodeType = SnapshotNodeType.RegistryValue,
                    HashState = HashEvidenceState.NotApplicable,
                    AclState = keyMember.AclState,
                    AclEvidence = keyMember.AclEvidence,
                    RegistryValueKind = key.GetValueKind(valueName).ToString()
                };
                SetData(member, Serialise(value));
                return member;
            }
            catch (Exception exception) when (IsAccessDenied(exception)) { return Unavailable(path, SnapshotNodeType.RegistryValue, EvidenceAvailability.AccessDenied); }
            catch { return Unavailable(path, SnapshotNodeType.RegistryValue, EvidenceAvailability.Failed); }
        }

        private void CaptureRoot(string fullName, List<BaselineMember> output)
        {
            if (!isIncluded(fullName))
            {
                return;
            }

            var separator = fullName.IndexOf('\\');
            var hiveName = separator < 0 ? fullName : fullName[..separator];
            var subKey = separator < 0 ? string.Empty : fullName[(separator + 1)..];
            using var hive = RegistryKey.OpenBaseKey(ParseHive(hiveName), RegistryView.Default);
            CaptureKey(hive, subKey, fullName.TrimEnd('\\'), output);
        }

        internal static bool IsAccessDenied(Exception exception) =>
            exception is UnauthorizedAccessException or SecurityException;
    }
}
