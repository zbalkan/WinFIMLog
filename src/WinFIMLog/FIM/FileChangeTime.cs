using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WinFIMLog.FIM
{
    /// <summary>Reads the time at which NTFS last changed a file or its metadata.</summary>
    /// <remarks>
    /// Windows moves this time for every change of content, size, attributes or permissions. Normal
    /// programs cannot set it, unlike the creation and write times.
    /// </remarks>
    internal static partial class FileChangeTime
    {
        // Windows can report a size change some time after the write that caused it.
        private static readonly TimeSpan NotificationDelay = TimeSpan.FromSeconds(10);

        /// <summary>Whether an attribute or size notification belongs to a change of the file.</summary>
        /// <remarks>
        /// Windows also sends these notifications when an unchanged system file is first opened. A file
        /// whose change time is unknown counts as changed, so that evidence is not lost.
        /// </remarks>
        internal static bool Confirms(DateTimeOffset? changeTime, DateTimeOffset notifiedAt) =>
            changeTime is not { } time || time >= notifiedAt - NotificationDelay;

        /// <summary>Returns the change time, or null when it cannot be read.</summary>
        internal static unsafe DateTimeOffset? TryGet(string path)
        {
            const int fileBasicInfo = 0;

            if (!OperatingSystem.IsWindows())
            {
                return null;
            }

            using var handle = OpenAttributes(path);
            FileBasicInformation information;
            return !handle.IsInvalid &&
                GetFileInformationByHandleEx(handle, fileBasicInfo, &information, (uint)sizeof(FileBasicInformation))
                ? FromFileTime(information.ChangeTime) : null;
        }

        /// <summary>Opens a file or folder without its content, which works while other programs use it.</summary>
        internal static SafeFileHandle OpenAttributes(string path)
        {
            const uint readAttributes = 0x80;
            const uint shareAll = 0x7;
            const uint openExisting = 3;
            const uint backupSemanticsAndOpenReparsePoint = 0x02200000;

            return CreateFile(path, readAttributes, shareAll, 0, openExisting, backupSemanticsAndOpenReparsePoint, 0);
        }

        /// <summary>Converts a stored time, or returns null for one that is not a valid date.</summary>
        /// <remarks>The value comes from the file system, where a program can store any number.</remarks>
        internal static DateTimeOffset? FromFileTime(long fileTime) =>
            fileTime > 0 && fileTime <= DateTime.MaxValue.Ticks - DateTime.FromFileTimeUtc(0).Ticks
                ? new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime)) : null;

        [LibraryImport("kernel32", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security,
            uint disposition, uint flags, nint template);

        [LibraryImport("kernel32")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static unsafe partial bool GetFileInformationByHandleEx(SafeFileHandle file, int kind,
            FileBasicInformation* information, uint size);

        [StructLayout(LayoutKind.Sequential)]
        private struct FileBasicInformation
        {
            public long CreationTime;
            public long LastAccessTime;
            public long LastWriteTime;
            public long ChangeTime;
            public uint FileAttributes;
        }
    }
}
