using System;
using LiteDB;
using NUlid;

namespace WinFIMLog.Snapshots
{
    public enum BaselineApplicability
    { Current, Superseded }

    public enum BaselineSource
    { FileSystem, Registry }

    /// <summary>Stable persisted baseline algorithm identifiers.</summary>
    public enum BaselineAlgorithm : int
    {
        Sha256 = 1,
        RegistryV2 = 2,
        TpmRsaPssSha256 = 3
    }

    /// <summary>DWORD-backed policy and preference values for optional TPM integrity hardening.</summary>
    public enum TpmIntegrityMode : int
    {
        Disabled = 0,
        PlatformRsaPssSha256 = 1
    }

    public enum BaselineStatus
    { Building, Reconciling, Complete, Invalid }

    public enum EvidenceAvailability
    { Available, AccessDenied, Vanished, Failed }

    public enum HashEvidenceState
    { Hashed, SkippedBySizeCap, Locked, AccessDenied, Vanished, Failed, NotApplicable }

    public enum ReconciliationChange
    { Created, Changed, Deleted }

    public enum SnapshotNodeType
    { File, Directory, ReparsePoint, RegistryKey, RegistryValue }

    public sealed class BaselineMember
    {
        public string AclEvidence { get; set; } = string.Empty;
        public EvidenceAvailability AclState { get; set; }
        public string BaselineId { get; set; } = string.Empty;
        public string? ContentHash { get; set; }

        /// <summary>
        ///     NTFS change time in UTC ticks. It is kept for investigations and not compared, because
        ///     harmless maintenance also moves it.
        /// </summary>
        public long? ChangeTimeTicks { get; set; }

        /// <summary>The compared evidence. The size counts only for a file that is too large to hash.</summary>
        /// <remarks>It is built from the other values. Storing it would nearly double the size of a member.</remarks>
        [BsonIgnore]
        public string Fingerprint => string.Join("|", NodeType, ContentHash, HashState,
            AclState, AclEvidence, string.Join("\u001f", StreamNames), LinkCount,
            IsSystem, IsSparse, IsTemporary, IsOffline, IsHidden, IsReadOnly,
            HashState == HashEvidenceState.SkippedBySizeCap ? SizeBytes : null,
            RegistryValueKind, RegistryValueData is null ? "" : Convert.ToBase64String(RegistryValueData));

        public HashEvidenceState HashState { get; set; }
        public string Id { get; set; } = Ulid.NewUlid().ToString();

        // Phase 4 D4 deliberately uses normalised path identity.
        public string Identity { get; set; } = string.Empty;

        public bool IsHidden { get; set; }
        public bool IsOffline { get; set; }
        public bool IsReadOnly { get; set; }
        public bool IsSparse { get; set; }
        public bool IsSystem { get; set; }
        public bool IsTemporary { get; set; }
        public int? LinkCount { get; set; }
        public SnapshotNodeType NodeType { get; set; }
        public string Path { get; set; } = string.Empty;
        public byte[]? RegistryValueData { get; set; }
        public string? RegistryValueKind { get; set; }
        public long? SizeBytes { get; set; }
        public string[] StreamNames { get; set; } = [];
    }

    public sealed class BaselineMetadata
    {
        public BaselineAlgorithm Algorithm { get; set; } = BaselineAlgorithm.Sha256;
        public BaselineApplicability Applicability { get; set; } = BaselineApplicability.Current;
        public DateTimeOffset? CompletedAt { get; set; }
        public string ConsistencyMethod { get; set; } = string.Empty;
        public string Id { get; set; } = Ulid.NewUlid().ToString();
        public string? InvalidReason { get; set; }
        public BaselineAlgorithm? IntegrityAlgorithm { get; set; }
        public byte[]? IntegrityManifestHash { get; set; }
        public byte[]? IntegrityPublicKey { get; set; }
        public byte[]? IntegritySignature { get; set; }
        public long ItemCount { get; set; }
        public int ObservationPasses { get; set; }
        /// <summary>
        ///     Version 2 adds hidden, read-only, size and change time. A new version starts a new
        ///     baseline, so that older ones without these values do not look changed.
        /// </summary>
        public const int FileSystemSchemaVersion = 2;

        public int SchemaVersion { get; set; } = 1;
        public string ScopeHash { get; set; } = string.Empty;
        public BaselineSource Source { get; set; }
        /// <summary>Identifies what is compared. Baselines with another value cannot be compared with this one.</summary>
        public string SourceIdentity { get; set; } = string.Empty;

        /// <summary>The drives or registry hives with items in this baseline, also those that were absent.</summary>
        public string[] Sources { get; set; } = [];

        /// <summary>Order of the baselines. Their times can be out of order after a clock change.</summary>
        public long Sequence { get; set; }
        public string? StartCursor { get; set; }
        public DateTimeOffset StartedAt { get; set; }
        public BaselineStatus Status { get; set; }
    }

    public sealed class ReconciliationResult
    {
        public string BaselineId { get; set; } = string.Empty;
        public ReconciliationChange Change { get; set; }
        public DateTimeOffset? DeliveredAt { get; set; }
        public int DeliveryAttempts { get; set; }
        public DateTimeOffset DetectedAt { get; set; }
        public string Id { get; set; } = Ulid.NewUlid().ToString();
        public string Identity { get; set; } = string.Empty;
        public string? NewPath { get; set; }
        public string? OldPath { get; set; }
        public string? PreviousBaselineId { get; set; }
    }
}
