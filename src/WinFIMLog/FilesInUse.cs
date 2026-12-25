using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using WinFIMLog.Utils;

namespace WinFIMLog
{
    /// <summary>Replaces and removes installed files that another program still uses.</summary>
    /// <remarks>
    /// Windows loads the event provider DLL into every program that shows event texts, such as Event
    /// Viewer or PowerShell. The file cannot be overwritten or deleted then, but it can be renamed. The
    /// program keeps the renamed file until it ends.
    /// </remarks>
    internal static partial class FilesInUse
    {
        internal const string AsideExtension = ".old";

        /// <summary>Copies a file. A target that is in use is renamed first, and put back if the copy fails.</summary>
        /// <returns>True if another program still uses the previous version.</returns>
        internal static bool Copy(string source, string target)
        {
            try
            {
                File.Copy(source, target, overwrite: true);
                return false;
            }
            catch (Exception exception) when (IsInUse(exception) && File.Exists(target))
            {
                var aside = Rename(target);
                try
                {
                    File.Copy(source, target, overwrite: true);
                }
                catch
                {
                    File.Move(aside, target, overwrite: true);
                    throw;
                }

                DeleteNowOrAtRestart(aside);
                return true;
            }
        }

        /// <summary>Deletes the files that an earlier installation had to set aside.</summary>
        internal static void DeleteSetAside(string directory)
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*" + AsideExtension).Where(IsSetAside).ToArray())
            {
                _ = TryDelete(file);
            }
        }

        /// <summary>Deletes a directory with its content.</summary>
        /// <returns>False if files are in use. Windows then removes the rest at the next restart.</returns>
        internal static bool DeleteDirectory(string directory)
        {
            // The running program comes last: once its file has another name, .NET can no longer load
            // assemblies from it.
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .OrderBy(IsRunningProgram).ToArray())
            {
                if (!TryDelete(file))
                {
                    DeleteNowOrAtRestart(IsSetAside(file) ? file : Rename(file));
                }
            }

            try
            {
                Directory.Delete(directory, recursive: true);
                return true;
            }
            catch (Exception exception) when (IsInUse(exception))
            {
                // Windows removes a directory at the restart only if it is empty by then, so the innermost
                // directories come first.
                foreach (var child in Directory.EnumerateDirectories(directory, "*", SearchOption.AllDirectories)
                    .OrderByDescending(path => path.Length).ToArray())
                {
                    NativeMethods.DeleteAtRestart(child);
                }

                NativeMethods.DeleteAtRestart(directory);
                return false;
            }
        }

        private static bool IsRunningProgram(string path) =>
            string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);

        // The new name is unique. A later installation therefore never puts a file where Windows has
        // been told to delete one.
        private static string Rename(string path)
        {
            var aside = $"{path}.{Guid.NewGuid():N}{AsideExtension}";
            File.Move(path, aside);
            return aside;
        }

        private static void DeleteNowOrAtRestart(string path)
        {
            if (!TryDelete(path))
            {
                NativeMethods.DeleteAtRestart(path);
            }
        }

        private static bool TryDelete(string path)
        {
            try
            {
                File.Delete(path);
                return true;
            }
            catch (Exception exception) when (IsInUse(exception))
            {
                return false;
            }
        }

        // Other programs may keep files with the same extension in this directory.
        private static bool IsSetAside(string path) => AsideName().IsMatch(Path.GetFileName(path));

        [GeneratedRegex(@"\.[0-9a-f]{32}\.old$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex AsideName();

        // Windows answers with "access denied" when a loaded DLL is deleted.
        private static bool IsInUse(Exception exception) => exception is IOException or UnauthorizedAccessException;
    }
}
