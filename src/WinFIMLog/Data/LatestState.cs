using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using WinFIMLog.FIM;
using static WinFIMLog.IO.FileSystem;

namespace WinFIMLog.Data
{
    /// <summary>What later changes of an item need to know about its state before them.</summary>
    public sealed class LatestState
    {
        /// <summary>The key of the item, see <see cref="KeyOf"/>.</summary>
        public byte[] Id { get; set; } = [];

        public string? Acl { get; set; }

        public string Entity { get; set; } = string.Empty;

        public string? Hash { get; set; }

        public ObjectType ObjectType { get; set; }

        public long? SizeBytes { get; set; }

        /// <summary>When the item got this state, in UTC.</summary>
        public DateTimeOffset Time { get; set; }

        /// <summary>Calculates the key from a name, without regard to case.</summary>
        /// <remarks>
        /// LiteDB refuses keys above 1022 bytes, and names can be longer. Any user can choose names, so
        /// the hash must not allow two names with the same key. It is calculated from the characters as
        /// they are, because an encoding would replace invalid ones and make different names equal.
        /// </remarks>
        internal static byte[] KeyOf(string entity) =>
            SHA256.HashData(MemoryMarshal.AsBytes(entity.ToUpperInvariant().AsSpan()));

        internal static LatestState Of(Change change) => new()
        {
            Id = KeyOf(change.Entity),
            Acl = change.ACLs,
            Entity = change.Entity,
            Hash = (change as FileSystemChange)?.CurrentHash,
            ObjectType = (change as FileSystemChange)?.ObjectType ?? ObjectType.Unknown,
            SizeBytes = (change as FileSystemChange)?.CurrentSizeBytes,
            Time = change.DateTime
        };
    }
}
