using System;
using Microsoft.Win32.SafeHandles;
using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;

namespace WinFIMLog.Utils
{
    internal static partial class NativeMethods
    {
        [LibraryImport("advapi32", SetLastError = true), SuppressUnmanagedCodeSecurity]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static partial int OpenProcessToken(IntPtr processHandle, // handle to process
            int desiredAccess, // desired access to process
            ref IntPtr tokenHandle // handle to open access token
        );

        /// <summary>Tells Windows to delete a file or an empty directory at the next restart.</summary>
        internal static void DeleteAtRestart(string path)
        {
            const uint delayUntilReboot = 4;
            if (!MoveFileEx(path, null, delayUntilReboot))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Windows cannot delete '{path}' at the next restart.");
            }
        }

        [LibraryImport("kernel32", EntryPoint = "MoveFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool MoveFileEx(string existingName, string? newName, uint flags);

        /// <summary>Returns the full path of the process executable, or null when it is not available.</summary>
        internal static unsafe string? GetProcessImagePath(int processId)
        {
            const uint queryLimitedInformation = 0x1000;
            const int maximumPathLength = 32768;

            using var process = OpenProcess(queryLimitedInformation, false, processId);
            if (process.IsInvalid)
            {
                return null;
            }

            var length = (uint)maximumPathLength;
            var path = ArrayPool<char>.Shared.Rent(maximumPathLength);
            try
            {
                fixed (char* buffer = path)
                {
                    return QueryFullProcessImageName(process, 0, buffer, ref length)
                        ? new string(path, 0, (int)length)
                        : null;
                }
            }
            finally
            {
                ArrayPool<char>.Shared.Return(path);
            }
        }

        [LibraryImport("kernel32", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static partial SafeProcessHandle OpenProcess(uint desiredAccess,
            [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

        [LibraryImport("kernel32", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static unsafe partial bool QueryFullProcessImageName(SafeProcessHandle process, uint flags,
            char* path, ref uint length);
    }
}
