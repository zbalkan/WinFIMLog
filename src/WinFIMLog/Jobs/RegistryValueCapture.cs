using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WinFIMLog.Jobs
{
    /// <summary>Makes the registry provider add the written data to its events.</summary>
    /// <remarks>
    /// Without this the data is always empty. The provider takes the option as a filter of exactly four
    /// bytes, which the event library cannot pass on. Windows documents the call but not the option.
    /// </remarks>
    internal static unsafe partial class RegistryValueCapture
    {
        // The provider sends no more than this for one value.
        internal const int MaximumLength = 2048;

        private const uint CaptureWrittenData = 2;
        private const uint EnableProvider = 1;
        private const byte Verbose = 5;
        private const int NameLength = 2048;

        /// <exception cref="Win32Exception">Windows refused the option.</exception>
        internal static void Enable(string sessionName, Guid provider, ulong keywords)
        {
            var option = CaptureWrittenData;
            var filter = new FilterDescriptor { Data = (ulong)&option, Size = sizeof(uint) };
            var parameters = new EnableParameters { Version = 2, Filter = &filter, FilterCount = 1 };
            Check(EnableTraceEx2(GetHandle(sessionName), &provider, EnableProvider, Verbose, keywords, 0, 0, &parameters));
        }

        private static ulong GetHandle(string sessionName)
        {
            const uint query = 0;
            const int structureLength = 120;
            const int handleOffset = 8;

            // EVENT_TRACE_PROPERTIES, followed by room for the file name and the session name.
            var properties = new byte[structureLength + 2 * NameLength];
            BinaryPrimitives.WriteInt32LittleEndian(properties, properties.Length);
            BinaryPrimitives.WriteInt32LittleEndian(properties.AsSpan(112), structureLength);
            BinaryPrimitives.WriteInt32LittleEndian(properties.AsSpan(116), structureLength + NameLength);
            fixed (byte* buffer = properties)
            {
                Check(ControlTrace(0, sessionName, buffer, query));
            }

            return BinaryPrimitives.ReadUInt64LittleEndian(properties.AsSpan(handleOffset));
        }

        private static void Check(uint error)
        {
            if (error != 0)
            {
                throw new Win32Exception((int)error);
            }
        }

        [LibraryImport("advapi32", EntryPoint = "ControlTraceW", StringMarshalling = StringMarshalling.Utf16)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static partial uint ControlTrace(ulong session, string name, byte* properties, uint control);

        [LibraryImport("advapi32")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static partial uint EnableTraceEx2(ulong session, Guid* provider, uint control, byte level,
            ulong matchAny, ulong matchAll, uint timeout, EnableParameters* parameters);

        [StructLayout(LayoutKind.Sequential)]
        private struct FilterDescriptor
        {
            internal ulong Data;
            internal uint Size;
            internal uint Type;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EnableParameters
        {
            internal uint Version;
            internal uint Property;
            internal uint Flags;
            internal Guid Source;
            internal FilterDescriptor* Filter;
            internal uint FilterCount;
        }
    }
}
