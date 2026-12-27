using System;
using System.IO;
using Microsoft.Win32;

namespace WinFIMLog.Snapshots
{
    internal enum SnapshotSourceState
    {
        Available,

        /// <summary>It exists but cannot be read now, such as a removed drive or the registry of a signed-out user.</summary>
        Unavailable,

        Gone
    }

    /// <summary>The drives and registry hives that a snapshot reads. Each can be absent on its own.</summary>
    internal static class SnapshotSources
    {
        private const string ProfileList = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\";
        private const string Users = @"HKEY_USERS\";
        private const string ClassesSuffix = "_Classes";

        /// <summary>Returns the drive or registry hive of a path.</summary>
        internal static string Of(string path)
        {
            if (!path.StartsWith("HKEY_", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetPathRoot(path) ?? string.Empty;
            }

            var end = path.IndexOf('\\', path.StartsWith(Users, StringComparison.OrdinalIgnoreCase) ? Users.Length : 0);
            return end < 0 ? path : path[..end];
        }

        internal static SnapshotSourceState StateOf(string source)
        {
            if (!source.StartsWith("HKEY_", StringComparison.OrdinalIgnoreCase))
            {
                return Directory.Exists(source) ? SnapshotSourceState.Available : SnapshotSourceState.Unavailable;
            }

            if (!source.StartsWith(Users, StringComparison.OrdinalIgnoreCase))
            {
                return SnapshotSourceState.Available;
            }

            var user = source[Users.Length..];
            using var hive = Registry.Users.OpenSubKey(user, false);
            if (hive is not null)
            {
                return SnapshotSourceState.Available;
            }

            using var profile = Registry.LocalMachine.OpenSubKey(ProfileList +
                (user.EndsWith(ClassesSuffix, StringComparison.OrdinalIgnoreCase) ? user[..^ClassesSuffix.Length] : user), false);
            return profile is null ? SnapshotSourceState.Gone : SnapshotSourceState.Unavailable;
        }
    }
}
