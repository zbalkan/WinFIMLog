using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using WinFIMLog.Configuration;
using WinFIMLog.FIM;
using WinFIMLog.Utils;
using WinFIMLog.Health;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Jobs
{
    internal partial class FileSystemMonitorJob : IDisposable
    {
        private readonly FileSystemCaptureQueue _capture;
        private readonly IHealthReporter _health;
        private readonly ILogger _logger;
        private readonly Settings _settings;
        private readonly ISnapshotCoordinator _snapshots;
        private readonly Action _replayGap;
        // Monitored directories without watchers, for example because they do not exist yet.
        private readonly HashSet<string> _unwatched = new(StringComparer.OrdinalIgnoreCase);
        private readonly Lock _watcherLock = new();
        private readonly List<DirectoryWatchers> _watchers;
        private bool _disposedValue;
        private bool _stopping;

        public FileSystemMonitorJob(ILogger logger, FileSystemCaptureQueue capture, IHealthReporter health,
            Settings settings, ISnapshotCoordinator snapshots, Action replayGap)
        {
            _logger = logger;
            _watchers = [];
            _capture = capture;
            _health = health;
            _settings = settings;
            _snapshots = snapshots;
            _replayGap = replayGap;
        }

        /// <summary>Applies watcher additions and removals for the effective scope.</summary>
        /// <remarks>
        /// A directory that cannot be watched does not affect the others. It is reported once and
        /// tried again at each call.
        /// Desired paths form a set and active watchers form a path-keyed dictionary because only
        /// membership is relevant. Keep these case-insensitive hash structures: scanning the
        /// watcher list once per desired path makes reconfiguration quadratic.
        /// </remarks>
        public void Reconfigure()
        {
            var configuration = _settings.Capture();
            var desired = new HashSet<string>(configuration.MonitoredPaths, StringComparer.OrdinalIgnoreCase);
            var failed = new List<(string Path, string Reason)>();
            var recovered = new List<string>();
            lock (_watcherLock)
            {
                if (_stopping)
                {
                    return;
                }

                var watchersByPath = new Dictionary<string, DirectoryWatchers>(StringComparer.OrdinalIgnoreCase);
                foreach (var watcher in _watchers.ToArray())
                {
                    var watcherPath = watcher.Changes.Path;
                    if (!watchersByPath.TryAdd(watcherPath, watcher))
                    {
                        DisposeWatchers(watcher);
                        _watchers.Remove(watcher);
                        _logger.LogWarning("Removed duplicate file system watcher for directory {Directory}", watcherPath);
                        continue;
                    }

                    if (desired.Contains(watcherPath) &&
                        watcher.Changes.InternalBufferSize == configuration.WatcherBufferSizeKB * 1024)
                    {
                        continue;
                    }

                    DisposeWatchers(watcher);
                    _watchers.Remove(watcher);
                    watchersByPath.Remove(watcherPath);
                    _logger.LogInformation("Removed file system watcher for directory {Directory}", watcherPath);
                }

                _unwatched.IntersectWith(desired);
                foreach (var path in desired)
                {
                    if (watchersByPath.ContainsKey(path))
                    {
                        continue;
                    }

                    try
                    {
                        _watchers.Add(CreateWatchers(path, configuration));
                    }
                    catch (Exception exception)
                    {
                        if (_unwatched.Add(path))
                        {
                            failed.Add((path, exception.GetType().Name));
                        }

                        continue;
                    }

                    _logger.LogInformation("Added file system watcher for directory {Directory}", path);
                    if (_unwatched.Remove(path))
                    {
                        recovered.Add(path);
                    }
                }
            }

            foreach (var (path, reason) in failed)
            {
                _health.CoverageGap("FileSystemWatcher", path, $"StartFailed:{reason}", 0);
            }

            foreach (var path in recovered)
            {
                ReportRecovery(path, "Watcher started");
            }
        }

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            Reconfigure();
            // Nothing was watched since the service stopped.
            _replayGap();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Normal source shutdown.
            }
            finally
            {
                Stop();
            }
        }

        private static string? SenderPath(EffectiveSettings configuration, string path) =>
            Array.Find(configuration.MonitoredPaths, root => PathScopeMatcher.IsWithin(root, path));

        /// <summary>Starts the two watchers of one directory.</summary>
        /// <remarks>
        /// A notification does not say what caused it. Windows can send attribute and size
        /// notifications without a change, so they have their own watcher and are confirmed later.
        /// </remarks>
        private DirectoryWatchers CreateWatchers(string path, EffectiveSettings configuration)
        {
            var changes = CreateWatcher(path, configuration, NotifyFilters.CreationTime
                                | NotifyFilters.DirectoryName
                                | NotifyFilters.FileName

                                // | NotifyFilters.LastAccess // This creates so much bloat.
                                | NotifyFilters.LastWrite
                                | NotifyFilters.Security);
            try
            {
                changes.Changed += OnChanged;
                changes.Renamed += OnRenamed;
                changes.Created += OnCreated;
                changes.Deleted += OnDeleted;
                changes.EnableRaisingEvents = true;

                var metadata = CreateWatcher(path, configuration, NotifyFilters.Attributes | NotifyFilters.Size);
                try
                {
                    metadata.Changed += OnMetadataChanged;
                    metadata.EnableRaisingEvents = true;
                    return new DirectoryWatchers(changes, metadata);
                }
                catch
                {
                    DisposeWatcher(metadata);
                    throw;
                }
            }
            catch
            {
                DisposeWatcher(changes);
                throw;
            }
        }

        private FileSystemWatcher CreateWatcher(string path, EffectiveSettings configuration, NotifyFilters filter)
        {
            var watcher = new FileSystemWatcher(path)
            {
                NotifyFilter = filter,
                IncludeSubdirectories = true,
                InternalBufferSize = configuration.WatcherBufferSizeKB * 1024,
                Filter = string.Empty,
                EnableRaisingEvents = false
            };
            watcher.Error += OnError;
            return watcher;
        }

        private void DisposeWatchers(DirectoryWatchers watchers)
        {
            DisposeWatcher(watchers.Changes);
            DisposeWatcher(watchers.Metadata);
        }

        private void DisposeWatcher(FileSystemWatcher watcher)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Changed -= OnChanged;
            watcher.Changed -= OnMetadataChanged;
            watcher.Renamed -= OnRenamed;
            watcher.Created -= OnCreated;
            watcher.Deleted -= OnDeleted;
            watcher.Error -= OnError;
            watcher.Dispose();
        }

        private void OnChanged(object sender, FileSystemEventArgs e) => ProcessEvent(e.FullPath, ChangeCategory.Changed);

        private void OnMetadataChanged(object sender, FileSystemEventArgs e) =>
            ProcessEvent(e.FullPath, ChangeCategory.Changed, needsConfirmation: true);

        private void OnCreated(object sender, FileSystemEventArgs e) => ProcessEvent(e.FullPath, ChangeCategory.Created);

        private void OnDeleted(object sender, FileSystemEventArgs e) => ProcessEvent(e.FullPath, ChangeCategory.Deleted);

        private void OnError(object sender, ErrorEventArgs e)
        {
            if (sender is not FileSystemWatcher failed)
            {
                return;
            }

            string? scope = null;
            Exception? restartFailure = null;
            try
            {
                lock (_watcherLock)
                {
                    var watchers = _watchers.Find(item => item.Changes == failed || item.Metadata == failed);
                    if (_stopping || watchers is null)
                    {
                        return;
                    }

                    scope = failed.Path;
                    _watchers.Remove(watchers);
                    DisposeWatchers(watchers);
                    var configuration = _settings.Capture();
                    if (!configuration.MonitoredPaths.Contains(scope, StringComparer.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    try
                    {
                        _watchers.Add(CreateWatchers(scope, configuration));
                    }
                    catch
                    {
                        _unwatched.Add(scope);
                        throw;
                    }
                }
            }
            catch (Exception exception)
            {
                restartFailure = exception;
            }

            if (scope is null)
            {
                return;
            }

            _health.CoverageGap("FileSystemWatcher", scope, e.GetException().GetType().Name);
            _replayGap();
            if (restartFailure is not null)
            { _health.CoverageGap("FileSystemWatcher", scope, $"RestartFailed:{restartFailure.GetType().Name}"); return; }
            ReportRecovery(scope, "Watcher source failure");
        }

        private void ReportRecovery(string scope, string reason)
        {
            _snapshots.RequestFileSystemSnapshot(reason, scope);
            _health.SourceRecovered("FileSystemWatcher", scope, "WatcherRecreated;ReconciliationStarted");
        }

        private void OnRenamed(object sender, RenamedEventArgs e)
        {
            var configuration = _settings.Capture();
            // FileSystemWatcher pairs OLD_NAME/NEW_NAME records only when they are adjacent in
            // one ReadDirectoryChangesW buffer. It can surface an incomplete RenamedEventArgs.
            var oldPath = string.IsNullOrEmpty(e.OldName) ? null : e.OldFullPath;
            var newPath = string.IsNullOrEmpty(e.Name) ? null : e.FullPath;
            var scope = (newPath is not null ? SenderPath(configuration, newPath) : null) ??
                (oldPath is not null ? SenderPath(configuration, oldPath) : null) ?? string.Empty;
            var notification = NormalizeRenameForScope(scope, oldPath, newPath,
                configuration.IsMonitoredPath, Moment.Now);
            if (notification is { } value)
            {
                Admit(value);
            }
        }

        internal static RawFileSystemNotification? NormalizeRenameForScope(string scope,
            string? oldPath, string? newPath, Func<string, bool> isMonitored,
            Moment capturedAt) => NormalizeRename(scope,
                oldPath is not null && isMonitored(oldPath) ? oldPath : null,
                newPath is not null && isMonitored(newPath) ? newPath : null,
                capturedAt);

        internal static RawFileSystemNotification? NormalizeRename(string scope, string? oldPath,
            string? newPath, Moment capturedAt)
        {
            if (oldPath is not null && newPath is not null)
            {
                return new(scope, newPath, ChangeCategory.Changed, capturedAt, oldPath, newPath);
            }

            // Do not invent the missing half. An unmatched old name is an observable removal;
            // an unmatched new name is an observable addition.
            if (oldPath is not null)
            {
                return new(scope, oldPath, ChangeCategory.Deleted, capturedAt);
            }
            return newPath is not null
                ? new(scope, newPath, ChangeCategory.Created, capturedAt)
                : null;
        }

        private void ProcessEvent(string path, ChangeCategory category, bool needsConfirmation = false)
        {
            var configuration = _settings.Capture();
            if (!configuration.IsMonitoredPath(path))
            {
                return;
            }

            Admit(new RawFileSystemNotification(
                SenderPath(configuration, path) ?? string.Empty, path, category, Moment.Now,
                NeedsConfirmation: needsConfirmation));
        }

        private void Admit(RawFileSystemNotification notification)
        {
            if (!_capture.TryAdmit(notification))
            {
                _replayGap();
            }
        }

        private void Stop()
        {
            lock (_watcherLock)
            {
                if (_stopping)
                {
                    return;
                }

                _stopping = true;
                foreach (var watcher in _watchers)
                {
                    DisposeWatchers(watcher);
                }

                _watchers.Clear();
            }
        }

        private sealed record DirectoryWatchers(FileSystemWatcher Changes, FileSystemWatcher Metadata);

        #region Dispose

        public void Dispose()
        {
            // Do not change this code. Put cleanup code in 'Dispose(bool disposing)' method
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }

        private void Dispose(bool disposing)
        {
            if (!_disposedValue)
            {
                if (disposing)
                {
                    Stop();
                }

                _disposedValue = true;
            }
        }

        #endregion Dispose
    }
}
