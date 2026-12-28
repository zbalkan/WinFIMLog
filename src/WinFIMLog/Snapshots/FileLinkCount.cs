using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using WinFIMLog.FIM;

namespace WinFIMLog.Snapshots
{
    internal static partial class FileLinkCount
    {
        /// <summary>Returns the number of names a file has, or null when it cannot be read.</summary>
        public static unsafe int? TryGet(string path)
        {
            const int fileStandardInfo = 1;

            if (!OperatingSystem.IsWindows())
            {
                return null;
            }

            // Opening the content would fail while another program writes to the file.
            using var handle = FileChangeTime.OpenAttributes(path);
            FileStandardInformation information;
            return !handle.IsInvalid &&
                GetFileInformationByHandleEx(handle, fileStandardInfo, &information, (uint)sizeof(FileStandardInformation))
                ? (int)information.NumberOfLinks : null;
        }

        [LibraryImport("kernel32")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static unsafe partial bool GetFileInformationByHandleEx(SafeFileHandle file, int kind,
            FileStandardInformation* information, uint size);

        [StructLayout(LayoutKind.Sequential)]
        private struct FileStandardInformation
        {
            public long AllocationSize;
            public long EndOfFile;
            public uint NumberOfLinks;
            public byte DeletePending;
            public byte Directory;
        }
    }
}
