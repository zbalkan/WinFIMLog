using System;
using System.Runtime.InteropServices;

namespace WinFIMLog.Utils
{
    /// <summary>Lowers the processor, disk and memory priority of the current thread until disposed.</summary>
    /// <remarks>Create and dispose it on the same thread, with no await in between.</remarks>
    internal sealed partial class BackgroundThreadMode : IDisposable
    {
        private const int Begin = 0x00010000;
        private const int End = 0x00020000;

        // A refusal only means that the work runs at normal priority.
        private readonly bool active = OperatingSystem.IsWindows() && SetThreadPriority(GetCurrentThread(), Begin);

        public void Dispose()
        {
            if (active)
            {
                _ = SetThreadPriority(GetCurrentThread(), End);
            }
        }

        [LibraryImport("kernel32")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static partial nint GetCurrentThread();

        [LibraryImport("kernel32")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetThreadPriority(nint thread, int priority);
    }
}
