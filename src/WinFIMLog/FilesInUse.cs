using System;
using System.IO;
using System.Linq;
using WinFIMLog.Utils;

namespace WinFIMLog
{
    /// <summary>Replaces and removes installed files that another program still uses.</summary>
    /// <remarks>
    /// Windows loads the event provider DLL into every program that shows event texts, such as Event
    /// Viewer or PowerShell. The file cannot be overwritten or deleted then, but it can be renamed. The
    /// program keeps the renamed file until it ends.
    /// </remarks>
    internal static class FilesInUse
    {
        internal const string AsideExtension = ".old";

        /// <summary>Copies a file. A target that is in use is renamed first, and put back if the copy fails.</summary>
        internal static void Copy(string source, string target)
        {
            try
            {
                File.Copy(source, target, overwrite: true);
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
            }
        }

        /// <summary>Deletes the files that an earlier installation had to set aside.</summary>
        internal static void DeleteSetAside(string directory)
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*" + AsideExtension).ToArray())
            {
                _ = TryDelete(file);
            }
        }

        /// <summary>Deletes a directory with its content.</summary>
        /// <returns>False if files are in use. Windows then removes the rest at the next restart.</returns>
        internal static bool DeleteDirectory(string directory)
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).ToArray())
            {
                if (!TryDelete(file) && !file.EndsWith(AsideExtension, StringComparison.OrdinalIgnoreCase))
                {
                    DeleteNowOrAtRestart(Rename(file));
                }
            }

            try
            {
                Directory.Delete(directory, recursive: true);
                return true;
            }
            catch (Exception exception) when (IsInUse(exception))
            {
                // Windows removes a directory at the restart only if it is empty by then.
                NativeMethods.DeleteAtRestart(directory);
                return false;
            }
        }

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

        // Windows answers with "access denied" when a loaded DLL is deleted.
        private static bool IsInUse(Exception exception) => exception is IOException or UnauthorizedAccessException;
    }
}
