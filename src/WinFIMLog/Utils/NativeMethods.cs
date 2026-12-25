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
        private enum KEY_INFORMATION_CLASS
        {
            KeyBasicInformation,            // A KEY_BASIC_INFORMATION structure is supplied.

            KeyNodeInformation,             // A KEY_NODE_INFORMATION structure is supplied.

            KeyFullInformation,             // A KEY_FULL_INFORMATION structure is supplied.

            KeyNameInformation,             // A KEY_NAME_INFORMATION structure is supplied.

            KeyCachedInformation,           // A KEY_CACHED_INFORMATION structure is supplied.

            KeyFlagsInformation,            // Reserved for system use.

            KeyVirtualizationInformation,   // A KEY_VIRTUALIZATION_INFORMATION structure is supplied.

            KeyHandleTagsInformation,       // Reserved for system use.

            MaxKeyInfoClass                 // The maximum value in this enumeration type.
        }

        [LibraryImport("advapi32", SetLastError = true), SuppressUnmanagedCodeSecurity]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static partial int OpenProcessToken(IntPtr processHandle, // handle to process
            int desiredAccess, // desired access to process
            ref IntPtr tokenHandle // handle to open access token
        );

        [StructLayout(LayoutKind.Sequential)]
        public struct KEY_NAME_INFORMATION
        {
            public uint NameLength;     // The size, in bytes, of the key name string in the Name array.

            public char[] Name;           // An array of wide characters that contains the name of the key.

            // This character string is not null-terminated. Only the first element in this array is
            // included in the KEY_NAME_INFORMATION structure definition. The storage for the
            // remaining elements in the array immediately follows this element.
        }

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
