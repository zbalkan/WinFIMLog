using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NUlid;
using WinFIMLog.Configuration;
using WinFIMLog.Data;
using WinFIMLog.Health;
using WinFIMLog.Integrity;
using WinFIMLog.Utils;

namespace WinFIMLog.Snapshots
{
    /// <summary>Coordinates independent, bounded Tier 0 source schedulers.</summary>
    public sealed class SnapshotService : BackgroundService, ISnapshotCoordinator
    {
        private const int MaximumListedPaths = 20;
        private static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(2);

        private readonly Channel<SnapshotRequest> fileSystemRequests = BoundedRequests();
        private readonly IHealthReporter health;
        private readonly ILogger<SnapshotService> logger;
        private readonly Channel<SnapshotRequest> registryRequests = BoundedRequests();
        private readonly BaselineRepository repository;
        private readonly RetentionOptions retention;
        private readonly Settings settings;
        private readonly SnapshotHealthState state;
        private readonly ITpmBaselineIntegrity tpmIntegrity;

        public SnapshotService(BaselineRepository repository, Settings settings,
            ILogger<SnapshotService> logger, IHealthReporter health, SnapshotHealthState state,
            IOptions<RetentionOptions> retention, ITpmBaselineIntegrity tpmIntegrity)
        {
            this.repository = repository;
            this.settings = settings;
            this.logger = logger;
            this.health = health;
            this.state = state;
            this.retention = retention.Value;
            this.tpmIntegrity = tpmIntegrity;
        }

        internal Func<string, SnapshotSourceState> StateOf { get; init; } = SnapshotSources.StateOf;
        internal int PendingFileSystemRequests => fileSystemRequests.Reader.Count;
        internal int PendingRegistryRequests => registryRequests.Reader.Count;

        public void RequestFileSystemSnapshot(string reason, string? affectedScope = null) =>
            fileSystemRequests.Writer.TryWrite(new SnapshotRequest(reason, affectedScope));

        public void RequestRegistrySnapshot(string reason, string? affectedScope = null) =>
            registryRequests.Writer.TryWrite(new SnapshotRequest(reason, affectedScope));

        public void RequestScopeSnapshot(string reason)
        {
            RequestFileSystemSnapshot(reason);
            if (settings.EnableRegistryMonitoring)
            {
                RequestRegistrySnapshot(reason);
            }
        }

        internal static TimeSpan RetryDelay(int failures) =>
            TimeSpan.FromSeconds(Math.Min(300, 1 << Math.Min(Math.Max(1, failures) - 1, 8)));

        internal async Task<bool> RunFileSystemSnapshot(CancellationToken cancellationToken)
        {
            var configuration = settings.Capture();
            var tpmEnabled = IsTpmIntegrityAvailable(configuration, FallbackAlgorithmFor(BaselineSource.FileSystem));
            var baseline = repository.Begin(BaselineSource.FileSystem, configuration.ScopeHash,
                // Only the files that are compared. Other settings must not restart the comparison.
                ScopeIdentity.Compute(configuration.MonitoredPaths, configuration.ExcludedPaths, configuration.ExcludedExtensions, [], []),
                BaselineMetadata.FileSystemSchemaVersion,
                algorithm: tpmEnabled ? BaselineAlgorithm.TpmRsaPssSha256 : FallbackAlgorithmFor(BaselineSource.FileSystem));
            try
            {
                var source = new FileSystemSnapshotSource(configuration.HashLimitMB, configuration.IsMonitoredPath);
                var fileTableRead = false;
                IReadOnlyList<string>? ListVolume(string volume, IReadOnlyList<string> roots)
                {
                    var paths = MftFileList.TryRead(volume, roots, configuration.HasExcludedExtension,
                        configuration.IsMonitoredPath, logger, cancellationToken);
                    fileTableRead |= paths is not null;
                    ReleaseMemory();
                    return paths;
                }

                var observation = await Task.Run(() =>
                {
                    // The scan reads every monitored file. In background mode Windows
                    // serves the disk requests of other programs first.
                    using var background = new BackgroundThreadMode();
                    return CursorlessSnapshotConvergence.Capture(
                        () => source.Capture(configuration.MonitoredPaths, ListVolume, cancellationToken),
                        first => new FileSystemSnapshotSource(configuration.HashLimitMB, configuration.IsMonitoredPath) { Earlier = first }
                            .Capture(configuration.MonitoredPaths, cancellationToken),
                        path => source.CaptureItem(path, cancellationToken),
                        () => cancellationToken.WaitHandle.WaitOne(RecheckInterval));
                }, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                baseline.ConsistencyMethod = fileTableRead ? "FileTableAndFolderAgreement" : "CursorlessItemAgreement";
                baseline.ObservationPasses = CursorlessSnapshotConvergence.Passes;
                BaselineMember? CaptureKnown(BaselineMember known, IReadOnlySet<string> _) =>
                    source.CaptureKnown(known.Path, configuration.MonitoredPaths, cancellationToken);
                string[] sources = [.. configuration.MonitoredPaths.Select(SnapshotSources.Of).Distinct(StringComparer.OrdinalIgnoreCase)];
                var (members, previous, firstSeen) = AddUnlisted(baseline, observation.Members, sources, CaptureKnown);
                if (tpmEnabled && !tpmIntegrity.TrySeal(baseline, members, out var tpmReason))
                {
                    // The baseline is now compared with another one, which can have other items.
                    ApplyTpmFallback(baseline, configuration.ScopeHash, tpmReason);
                    (members, previous, firstSeen) = AddUnlisted(baseline, members, sources, CaptureKnown);
                }
                ReleaseMemory();
                _ = repository.ReconcileAndComplete(baseline, members, previous, firstSeen);
                logger.LogInformation("Completed filesystem baseline {BaselineId} with {ItemCount} members for ScopeHash {ScopeHash}",
                    baseline.Id, baseline.ItemCount, baseline.ScopeHash);
                if (observation.StillChanging.Count > 0)
                {
                    logger.LogInformation("Filesystem baseline {BaselineId} stores {ItemCount} items as last seen because they kept changing: {Paths}",
                        baseline.Id, observation.StillChanging.Count,
                        string.Join("; ", observation.StillChanging.Take(MaximumListedPaths)));
                }

                repository.CompactAfterCompletion(baseline, retention.BaselineGenerations);
                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            { repository.MarkInvalid(baseline, "Service stopped during scan"); throw; }
            catch (Exception exception)
            { repository.MarkInvalid(baseline, exception.GetType().Name); logger.LogError(exception, "Filesystem baseline {BaselineId} failed", baseline.Id); return false; }
        }

        internal async Task<bool> RunRegistrySnapshot(CancellationToken cancellationToken)
        {
            var configuration = settings.Capture();
            var tpmEnabled = IsTpmIntegrityAvailable(configuration, FallbackAlgorithmFor(BaselineSource.Registry));
            IReadOnlyList<string> resolvedRoots;
            try { resolvedRoots = RegistrySnapshotSource.ResolveRoots(configuration.MonitoredKeys); }
            catch (Exception exception)
            {
                logger.LogError(exception, "Could not resolve the active-user registry hive manifest");
                return false;
            }
            var baseline = repository.Begin(BaselineSource.Registry, configuration.ScopeHash,
                ScopeIdentity.Compute([], [], [], configuration.MonitoredKeys, configuration.ExcludedKeys),
                algorithm: tpmEnabled ? BaselineAlgorithm.TpmRsaPssSha256 : FallbackAlgorithmFor(BaselineSource.Registry));
            baseline.ConsistencyMethod = "ResolvedLoadedHiveManifest";
            baseline.ObservationPasses = 1;
            try
            {
                var source = new RegistrySnapshotSource(configuration.IsMonitoredKey);
                BaselineMember? CaptureKnown(BaselineMember known, IReadOnlySet<string> earlier) => source.CaptureKnown(known,
                    path => earlier.Contains(RegistrySnapshotSource.Identity(path, SnapshotNodeType.RegistryKey)));
                string[] sources = [.. resolvedRoots.Select(SnapshotSources.Of).Distinct(StringComparer.OrdinalIgnoreCase)];
                var (members, previous, firstSeen) = AddUnlisted(baseline,
                    await Task.Run(() => source.CaptureResolved(resolvedRoots), cancellationToken), sources, CaptureKnown);
                if (tpmEnabled && !tpmIntegrity.TrySeal(baseline, members, out var tpmReason))
                {
                    ApplyTpmFallback(baseline, configuration.ScopeHash, tpmReason);
                    (members, previous, firstSeen) = AddUnlisted(baseline, members, sources, CaptureKnown);
                }
                _ = repository.ReconcileAndComplete(baseline, members, previous, firstSeen);
                logger.LogInformation("Completed registry baseline {BaselineId} with {ItemCount} members for ScopeHash {ScopeHash}",
                    baseline.Id, baseline.ItemCount, baseline.ScopeHash);
                repository.CompactAfterCompletion(baseline, retention.BaselineGenerations);
                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            { repository.MarkInvalid(baseline, "Service stopped during scan"); throw; }
            catch (Exception exception)
            { repository.MarkInvalid(baseline, exception.GetType().Name); logger.LogError(exception, "Registry baseline {BaselineId} failed", baseline.Id); return false; }
        }

        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(
                                    RunSourceLoop(BaselineSource.FileSystem, fileSystemRequests.Reader, stoppingToken),
            RunSourceLoop(BaselineSource.Registry, registryRequests.Reader, stoppingToken));

        /// <summary>Adds the items of the previous baseline that the scan did not list but that are not gone.</summary>
        /// <remarks>
        /// A folder or key that cannot be read must not make its content look deleted. Items on a drive or
        /// in a user's registry that is absent now keep their last state, so they are compared when it returns.
        /// </remarks>
        /// <param name="sources">The drives or registry hives that this snapshot covers.</param>
        /// <param name="captureKnown">Captures an item, given all identities of the previous baseline.</param>
        /// <returns>All members, the previous baseline, and the sources that no earlier baseline contained.</returns>
        private (IReadOnlyList<BaselineMember> Members, PreviousBaseline? Previous, IReadOnlySet<string> FirstSeen) AddUnlisted(
            BaselineMetadata baseline, IReadOnlyList<BaselineMember> listed, string[] sources, Func<BaselineMember, IReadOnlySet<string>, BaselineMember?> captureKnown)
        {
            var states = new Dictionary<string, SnapshotSourceState>(StringComparer.OrdinalIgnoreCase);
            SnapshotSourceState State(string source) => states.TryGetValue(source, out var state) ? state : states[source] = StateOf(source);
            baseline.Sources = [.. sources.Where(x => State(x) == SnapshotSourceState.Available)];

            var previous = repository.Previous(baseline);
            var earlier = previous?.Members ?? [];
            var earlierIdentities = earlier.Select(x => x.Identity).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var listedIdentities = listed.Where(x => State(SnapshotSources.Of(x.Path)) != SnapshotSourceState.Unavailable)
                .Select(x => x.Identity).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var added = new List<BaselineMember>();
            var kept = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in earlier.Where(x => !listedIdentities.Contains(x.Identity)))
            {
                var source = SnapshotSources.Of(item.Path);
                var current = State(source) == SnapshotSourceState.Unavailable ? null : captureKnown(item, earlierIdentities);
                if (current is null && State(source) == SnapshotSourceState.Available)
                {
                    // The source can have disappeared since it was checked.
                    states[source] = StateOf(source);
                }

                if (current is null && State(source) == SnapshotSourceState.Unavailable)
                {
                    current = item;
                    current.Id = Ulid.NewUlid().ToString();
                    kept[source] = kept.GetValueOrDefault(source) + 1;
                }

                if (current is not null)
                {
                    added.Add(current);
                }
            }

            ReportKept(baseline, kept);
            var known = previous?.Baseline.Sources ?? sources;
            baseline.Sources = [.. baseline.Sources.Union(known.Where(x => State(x) == SnapshotSourceState.Unavailable && previous is not null),
                StringComparer.OrdinalIgnoreCase)];
            var firstSeen = baseline.Sources.Except(known, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (firstSeen.Count > 0)
            {
                logger.LogInformation("{Source} baseline {BaselineId} records {Sources} for the first time. The items there are not reported as created",
                    baseline.Source, baseline.Id, string.Join("; ", firstSeen));
            }

            return ([.. listed.Where(x => listedIdentities.Contains(x.Identity)), .. added], previous, firstSeen);
        }

        private void ReportKept(BaselineMetadata baseline, Dictionary<string, int> kept)
        {
            foreach (var (source, count) in kept)
            {
                // Users sign out all the time, but a monitored drive should not disappear.
                if (baseline.Source == BaselineSource.FileSystem)
                {
                    health.CoverageGap("FileSystemSnapshot", source, "DriveUnavailable;LastStateKept", 0);
                }
                else
                {
                    logger.LogInformation("Registry baseline {BaselineId} keeps the last state of {ItemCount} items of {Hive}, which is not loaded",
                        baseline.Id, count, source);
                }
            }
        }

        internal static BaselineAlgorithm FallbackAlgorithmFor(BaselineSource source) => source switch
        {
            BaselineSource.FileSystem => BaselineAlgorithm.Sha256,
            BaselineSource.Registry => BaselineAlgorithm.RegistryV2,
            _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Unsupported baseline source.")
        };

        private bool IsTpmIntegrityAvailable(EffectiveSettings configuration, BaselineAlgorithm fallbackAlgorithm)
        {
            if (configuration.TpmIntegrityMode != TpmIntegrityMode.PlatformRsaPssSha256)
            {
                return false;
            }

            if (tpmIntegrity.TryPrepare(out var reason))
            {
                return true;
            }

            health.TpmIntegrityUnavailable(configuration.ScopeHash, reason, fallbackAlgorithm);
            logger.LogError("TPM integrity policy is enabled but unavailable. Falling back to {FallbackAlgorithm}: {Reason}",
                fallbackAlgorithm, reason);
            return false;
        }

        private void ApplyTpmFallback(BaselineMetadata baseline, string scopeHash, string reason)
        {
            var fallbackAlgorithm = FallbackAlgorithmFor(baseline.Source);
            baseline.Algorithm = fallbackAlgorithm;
            baseline.IntegrityAlgorithm = null;
            baseline.IntegrityManifestHash = null;
            baseline.IntegrityPublicKey = null;
            baseline.IntegritySignature = null;
            repository.RestoreFallbackApplicability(baseline);
            health.TpmIntegrityUnavailable(scopeHash, reason, fallbackAlgorithm);
            logger.LogError("TPM integrity signing failed. Baseline {BaselineId} will use {FallbackAlgorithm}: {Reason}",
                baseline.Id, fallbackAlgorithm, reason);
        }

        private static Channel<SnapshotRequest> BoundedRequests() => Channel.CreateBounded<SnapshotRequest>(
            new BoundedChannelOptions(1)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropWrite
            });

        private static void DrainRequests(ChannelReader<SnapshotRequest> reader)
        { while (reader.TryRead(out _)) { } }

        private static async Task<SnapshotRequest?> WaitForRequestOrDelay(ChannelReader<SnapshotRequest> reader,
            TimeSpan delay, CancellationToken cancellationToken)
        {
            if (delay > TimeSpan.FromSeconds(5))
            {
                delay = TimeSpan.FromSeconds(5);
            }

            var timer = Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, cancellationToken);
            var available = reader.WaitToReadAsync(cancellationToken).AsTask();
            if (await Task.WhenAny(timer, available) == timer)
            {
                return null;
            }

            return reader.TryRead(out var request) ? request : null;
        }

        private async Task RunSourceLoop(BaselineSource source, ChannelReader<SnapshotRequest> requests,
                                    CancellationToken cancellationToken)
        {
            var due = TimeSpan.Zero;
            var failures = 0;
            while (!cancellationToken.IsCancellationRequested)
            {
                var configuration = settings.Capture();
                if (source == BaselineSource.Registry && !configuration.EnableRegistryMonitoring)
                {
                    await WaitForRequestOrDelay(requests, TimeSpan.FromSeconds(5), cancellationToken);
                    continue;
                }

                var now = Moment.CounterNow;
                if (now < due)
                {
                    var request = await WaitForRequestOrDelay(requests, due - now, cancellationToken);
                    if (request is null)
                    {
                        continue;
                    }

                    logger.LogWarning(
                        "Tier 0 {Source} full snapshot requested: {Reason}; affected scope {AffectedScope} promoted to full configured scope",
                        source, request.Reason, request.AffectedScope ?? "all configured scope");
                    DrainRequests(requests);
                }

                state.Started(source);
                var succeeded = false;
                try
                {
                    succeeded = source == BaselineSource.FileSystem
                        ? await RunFileSystemSnapshot(cancellationToken)
                        : await RunRegistrySnapshot(cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    // An exception that leaves this method stops the whole service.
                    logger.LogError(exception, "The {Source} snapshot could not be started or marked as failed", source);
                }

                if (succeeded)
                {
                    state.Succeeded(source);
                    if (failures > 0)
                    {
                        health.SourceRecovered($"{source}Snapshot", configuration.ScopeHash,
                            $"CompletedAfter{failures}Failures");
                    }

                    failures = 0;
                    var interval = source == BaselineSource.FileSystem
                        ? configuration.FileSystemSnapshotInterval : configuration.RegistrySnapshotInterval;
                    due = Moment.CounterNow + TimeSpan.FromSeconds(interval);
                }
                else
                {
                    failures++;
                    state.Failed(source, failures);
                    health.CoverageGap($"{source}Snapshot", configuration.ScopeHash,
                        $"ScanFailed;RetryAttempt={failures}", 0);
                    due = Moment.CounterNow + RetryDelay(failures);
                }

                // The snapshot method keeps its data until it has returned completely, which is after this
                // code continues. An immediate release would find everything still in use.
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                ReleaseMemory();
            }
        }

        /// <summary>Returns unused memory to Windows.</summary>
        /// <remarks>
        /// Reading the file table and loading a baseline need hundreds of megabytes for a moment, and .NET
        /// keeps them. This runs only between the steps of a snapshot, because it pauses the whole service briefly.
        /// </remarks>
        private static void ReleaseMemory() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

        private sealed record SnapshotRequest(string Reason, string? AffectedScope);
    }
}
