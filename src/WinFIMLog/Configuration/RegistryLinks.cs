using System;
using System.Globalization;
using Microsoft.Win32;

namespace WinFIMLog.Configuration
{
    /// <summary>Gives every registry key one name, also when it can be reached through a built-in link.</summary>
    /// <remarks>
    /// Windows reports a change under the real path of the key, while people and SIEM rules use the link:
    /// the current control set, the classes of a user, and the hive of the system account.
    /// </remarks>
    internal static class RegistryLinks
    {
        private const string ControlSetPrefix = @"HKEY_LOCAL_MACHINE\SYSTEM\ControlSet";
        private const string CurrentControlSet = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet";
        private const string UsersPrefix = @"HKEY_USERS\";
        private const string ClassesSuffix = "_Classes";
        private const string DefaultHive = ".DEFAULT";
        private const string SystemSid = "S-1-5-18";

        // Windows selects the control set when it starts, so the number is fixed while the service runs.
        private static readonly Lazy<int> Selected = new(ReadSelectedControlSet);

        internal static string ToCommonPath(string path) => ToCommonPath(path, Selected.Value);

        internal static string ToCommonPath(string path, int selectedControlSet)
        {
            if (path.StartsWith(ControlSetPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var end = SegmentEnd(path, ControlSetPrefix.Length);
                Span<char> selected = stackalloc char[11];
                return selectedControlSet > 0 &&
                    selectedControlSet.TryFormat(selected, out var length, "D3", CultureInfo.InvariantCulture) &&
                    path.AsSpan(ControlSetPrefix.Length, end - ControlSetPrefix.Length).SequenceEqual(selected[..length])
                    ? string.Concat(CurrentControlSet, path.AsSpan(end))
                    : path;
            }

            if (!path.StartsWith(UsersPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return path;
            }

            var hiveEnd = SegmentEnd(path, UsersPrefix.Length);
            var hive = path.AsSpan(UsersPrefix.Length, hiveEnd - UsersPrefix.Length);
            if (hive.Equals(DefaultHive, StringComparison.OrdinalIgnoreCase))
            {
                return string.Concat(UsersPrefix, SystemSid, path.AsSpan(hiveEnd));
            }

            return hive.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) &&
                hive.EndsWith(ClassesSuffix, StringComparison.OrdinalIgnoreCase)
                ? string.Concat(UsersPrefix, hive[..^ClassesSuffix.Length], @"\Software\Classes", path.AsSpan(hiveEnd))
                : path;
        }

        private static int SegmentEnd(string path, int start)
        {
            var separator = path.IndexOf('\\', start);
            return separator < 0 ? path.Length : separator;
        }

        private static int ReadSelectedControlSet()
        {
            if (!OperatingSystem.IsWindows())
            {
                return 0;
            }

            using var select = Registry.LocalMachine.OpenSubKey(@"SYSTEM\Select", false);
            return select?.GetValue("Current") is int number
                ? number
                : throw new InvalidOperationException(@"Windows does not name the current control set in HKLM\SYSTEM\Select.");
        }
    }
}
