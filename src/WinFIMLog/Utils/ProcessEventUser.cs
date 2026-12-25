using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace WinFIMLog.Utils
{
    /// <summary>Reads the user from a kernel process event, which the event library does not expose.</summary>
    /// <remarks>
    /// The process can no longer be asked once it has ended, but the event of its start names its user.
    /// Layout on 64-bit Windows: https://learn.microsoft.com/windows/win32/etw/process-typegroup1
    /// </remarks>
    internal static class ProcessEventUser
    {
        private const int FlagsVersion = 4;
        private const int MaximumSubAuthorities = 15;
        private const int SidHeaderLength = 8;
        private const int TokenUserLength = 16;

        /// <summary>
        /// Returns the SID, or null unless the program's name follows it as documented. With an unknown
        /// layout the user stays empty instead of being wrong.
        /// </summary>
        internal static string? ReadSid(ReadOnlySpan<byte> data, int version, Func<string, bool> isProgramName)
        {
            // Key (8), process, parent and session IDs and exit status (4 each), page table (8), flags (4).
            var tokenUser = version >= FlagsVersion ? 36 : 32;
            if (data.Length < tokenUser + TokenUserLength + SidHeaderLength ||
                BinaryPrimitives.ReadUInt64LittleEndian(data[tokenUser..]) == 0)
            {
                return null;
            }

            var sid = data[(tokenUser + TokenUserLength)..];
            int subAuthorities = sid[1];
            var length = SidHeaderLength + subAuthorities * sizeof(uint);
            if (sid[0] != 1 || subAuthorities is 0 or > MaximumSubAuthorities || sid.Length <= length)
            {
                return null;
            }

            var name = sid[length..];
            var end = name.IndexOf((byte)0);
            if (end <= 0 || !isProgramName(Encoding.UTF8.GetString(name[..end])))
            {
                return null;
            }

            var authority = ((ulong)BinaryPrimitives.ReadUInt16BigEndian(sid[2..]) << 32) |
                BinaryPrimitives.ReadUInt32BigEndian(sid[4..]);
            var text = new StringBuilder("S-1-").Append(authority.ToString(CultureInfo.InvariantCulture));
            for (var index = 0; index < subAuthorities; index++)
            {
                var subAuthority = BinaryPrimitives.ReadUInt32LittleEndian(sid[(SidHeaderLength + index * sizeof(uint))..]);
                text.Append('-').Append(subAuthority.ToString(CultureInfo.InvariantCulture));
            }

            return text.ToString();
        }
    }
}
