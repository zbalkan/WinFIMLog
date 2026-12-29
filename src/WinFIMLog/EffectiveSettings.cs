using System.Text.RegularExpressions;
using WinFIMLog.Configuration;
using WinFIMLog.Snapshots;

namespace WinFIMLog
{
    /// <summary>One immutable configuration generation.</summary>
    public sealed record EffectiveSettings
    {
        /// <summary>Maximum raw filesystem notifications held in memory.</summary>
        internal int CaptureQueueCapacity { get; init; } = 8192;

        /// <summary>
        ///     Switch to enable/disable latest-state live projections. Tier 0 and the durable
        ///     delivery outbox always require the local database.
        /// </summary>
        internal bool EnableLocalDatabase { get; init; } = true;

        /// <summary>Switch to enable/disable Registry monitoring.</summary>
        internal bool EnableRegistryMonitoring { get; init; }

        /// <summary>File extensions to exclude from monitoring.</summary>
        internal string[] ExcludedExtensions { get; init; } = [];

        internal Regex? ExcludedExtensionsPattern { get; init; }

        /// <summary>Registry keys to exclude from monitoring.</summary>
        internal string[] ExcludedKeys { get; init; } = [];

        /// <summary>Filesystem directories to exclude from monitoring, with resolved wildcards.</summary>
        internal string[] ExcludedPaths { get; init; } = [];

        /// <summary>Seconds between authoritative filesystem snapshots.</summary>
        internal int FileSystemSnapshotInterval { get; init; } = 21600;

        /// <summary>Size above which files are not hashed.</summary>
        internal int HashLimitMB { get; init; }

        /// <summary>Seconds between health records. 0 disables them.</summary>
        internal int HeartbeatInterval { get; init; }

        /// <summary>Registry keys to monitor.</summary>
        internal string[] MonitoredKeys { get; init; } = [];

        /// <summary>Filesystem directories to monitor, with resolved wildcards.</summary>
        internal string[] MonitoredPaths { get; init; } = [];

        internal RegistryScopeMatcher RegistryScopeMatcher { get; init; } = null!;

        /// <summary>Seconds between authoritative registry snapshots.</summary>
        internal int RegistrySnapshotInterval { get; init; } = 21600;

        /// <summary>SHA-256 identity of the canonical effective scope.</summary>
        internal string ScopeHash { get; init; } = string.Empty;

        /// <summary>Seconds between wildcard scope re-resolution checks.</summary>
        internal int ScopeReresolutionInterval { get; init; } = 30;

        /// <summary>Optional TPM signature of the baselines.</summary>
        internal TpmIntegrityMode TpmIntegrityMode { get; init; }

        /// <summary>The public key of the TPM baseline signature.</summary>
        internal byte[] TpmIntegrityPublicKey { get; init; } = [];

        /// <summary>FileSystemWatcher native buffer size in KiB (8-64).</summary>
        internal int WatcherBufferSizeKB { get; init; } = 64;

        public bool IsMonitoredKey(string keyName) => RegistryScopeMatcher.IsMatch(keyName);

        public bool IsMonitoredPath(string path) =>
            PathScopeMatcher.IsWithinAny(MonitoredPaths, path) &&
            !PathScopeMatcher.IsWithinAny(ExcludedPaths, path) &&
            !HasExcludedExtension(path);

        /// <summary>Tells whether the end of a path or of a name alone is excluded.</summary>
        internal bool HasExcludedExtension(string pathOrName) => ExcludedExtensionsPattern?.IsMatch(pathOrName) ?? false;
    }
}
