using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WinFIMLog.FIM
{
    /// <summary>A change of a name on an NTFS volume, as the change journal recorded it.</summary>
    /// <param name="File">The number of the file. NTFS does not use the same number for another file.</param>
    internal sealed record JournalEntry(ulong File, ulong Folder, string Name, uint Reason, bool IsFolder, DateTimeOffset Time)
    {
        internal const uint Created = 0x100;
        internal const uint Deleted = 0x200;
        internal const uint OldName = 0x1000;
        internal const uint NewName = 0x2000;
    }

    /// <summary>The number of a journal and the range of positions that it still contains.</summary>
    internal readonly record struct JournalRange(ulong JournalId, long First, long Next);

    /// <summary>Reads the change journal of one NTFS volume.</summary>
    internal sealed unsafe partial class ChangeJournal : IDisposable
    {
        private const uint QueryJournal = 0x900F4;
        private const uint ReadJournal = 0x900BB;
        private const uint ReadFileEntry = 0x900EB;
        private const int JournalNotActive = 1179;
        private const int JournalDeleteInProgress = 1178;

        private readonly SafeFileHandle volume;

        private ChangeJournal(SafeFileHandle volume) => this.volume = volume;

        /// <param name="drive">A drive such as <c>C:</c>.</param>
        internal static ChangeJournal Open(string drive)
        {
            const uint genericRead = 0x80000000;
            const uint shareAll = 0x7;
            const uint openExisting = 3;
            var volume = CreateFile($@"\\.\{drive}", genericRead, shareAll, 0, openExisting, 0, 0);
            return volume.IsInvalid ? throw new Win32Exception(Marshal.GetLastPInvokeError()) : new ChangeJournal(volume);
        }

        public void Dispose() => volume.Dispose();

        /// <summary>Returns the range of the journal, or null if the volume has none.</summary>
        internal JournalRange? Query()
        {
            JournalData data;
            if (DeviceIoControl(volume, QueryJournal, null, 0, &data, (uint)sizeof(JournalData), out _, 0))
            {
                return new JournalRange(data.JournalId, data.FirstUsn, data.NextUsn);
            }

            var error = Marshal.GetLastPInvokeError();
            return error is JournalNotActive or JournalDeleteInProgress ? null : throw new Win32Exception(error);
        }

        /// <summary>Reads every created, deleted and renamed item from a position to the end.</summary>
        /// <param name="next">The position after the last entry.</param>
        internal IEnumerable<JournalEntry> Read(ulong journalId, long from, Action<long> next)
        {
            var buffer = new byte[64 * 1024];
            while (true)
            {
                var length = ReadBlock(journalId, from, buffer);
                var position = BinaryPrimitives.ReadInt64LittleEndian(buffer);
                next(position);
                for (var offset = sizeof(long); offset < length;)
                {
                    yield return Parse(buffer.AsSpan(offset), out var size);
                    offset += size;
                }

                if (position <= from)
                {
                    yield break;
                }

                from = position;
            }
        }

        /// <summary>Returns the current name of an existing file and its folder, or null if it cannot be opened.</summary>
        internal (ulong Folder, string Name)? Find(ulong file)
        {
            const uint shareAll = 0x7;
            const uint backupSemanticsAndOpenReparsePoint = 0x02200000;
            var id = new FileId { Size = (uint)sizeof(FileId), Number = file };
            using var handle = OpenFileById(volume, &id, 0, shareAll, 0, backupSemanticsAndOpenReparsePoint);
            if (handle.IsInvalid)
            {
                return null;
            }

            // The longest name of 255 characters needs 570 bytes.
            Span<byte> buffer = stackalloc byte[1024];
            fixed (byte* output = buffer)
            {
                if (!DeviceIoControl(handle, ReadFileEntry, null, 0, output, (uint)buffer.Length, out _, 0))
                {
                    return null;
                }
            }

            var entry = Parse(buffer, out _);
            return (entry.Folder, entry.Name);
        }

        /// <summary>Reads one USN_RECORD_V2.</summary>
        internal static JournalEntry Parse(ReadOnlySpan<byte> record, out int size)
        {
            size = BinaryPrimitives.ReadInt32LittleEndian(record);
            var version = BinaryPrimitives.ReadUInt16LittleEndian(record[4..]);
            if (version != 2 || size < 60 || size > record.Length)
            {
                throw new NotSupportedException($"The change journal contains an entry of version {version} with {size} bytes.");
            }

            const uint folderAttribute = 0x10;
            var name = record.Slice(BinaryPrimitives.ReadUInt16LittleEndian(record[58..]), BinaryPrimitives.ReadUInt16LittleEndian(record[56..]));
            return new JournalEntry(
                BinaryPrimitives.ReadUInt64LittleEndian(record[8..]),
                BinaryPrimitives.ReadUInt64LittleEndian(record[16..]),
                new string(MemoryMarshal.Cast<byte, char>(name)),
                BinaryPrimitives.ReadUInt32LittleEndian(record[40..]),
                (BinaryPrimitives.ReadUInt32LittleEndian(record[52..]) & folderAttribute) != 0,
                FileChangeTime.FromFileTime(BinaryPrimitives.ReadInt64LittleEndian(record[32..])) ?? DateTimeOffset.UtcNow);
        }

        private int ReadBlock(ulong journalId, long from, byte[] buffer)
        {
            var request = new ReadRequest
            {
                From = from,
                Reasons = JournalEntry.Created | JournalEntry.Deleted | JournalEntry.OldName | JournalEntry.NewName,
                JournalId = journalId
            };
            fixed (byte* output = buffer)
            {
                return DeviceIoControl(volume, ReadJournal, &request, (uint)sizeof(ReadRequest), output, (uint)buffer.Length, out var length, 0)
                    ? (int)length : throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }

        [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security,
            uint disposition, uint flags, nint template);

        [LibraryImport("kernel32", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool DeviceIoControl(SafeFileHandle device, uint code, void* input, uint inputSize,
            void* output, uint outputSize, out uint returned, nint overlapped);

        [LibraryImport("kernel32", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static partial SafeFileHandle OpenFileById(SafeFileHandle volume, FileId* id, uint access, uint share,
            nint security, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        private struct FileId
        {
            public uint Size;
            public uint Kind;
            public ulong Number;
            public ulong Unused;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JournalData
        {
            public ulong JournalId;
            public long FirstUsn;
            public long NextUsn;
            public long LowestValidUsn;
            public long MaxUsn;
            public ulong MaximumSize;
            public ulong AllocationDelta;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ReadRequest
        {
            public long From;
            public uint Reasons;
            public uint OnlyWhenClosed;
            public ulong Timeout;
            public ulong BytesToWaitFor;
            public ulong JournalId;
        }
    }
}
