using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.Extensions.Logging;
using WinFIMLog.Configuration;
using WinFIMLog.FIM;
using WinFIMLog.Health;
using WinFIMLog.Snapshots;
using WinFIMLog.Utils;
using NtKeywords = Microsoft.Diagnostics.Tracing.Parsers.KernelTraceEventParser.Keywords;

namespace WinFIMLog.Jobs
{
    /// <summary>
    ///     A class capturing Registry events.
    /// </summary>
    /// <see href="https://github.com/lowleveldesign/lowleveldesign-blog-samples/blob/master/monitoring-registry-activity-with-etw/Program.fs" />
    internal partial class RegistryMonitorJob : IDisposable
    {
        private const string ETWSessionName = "RegistryWatcher";

        private const string RundownSessionName = "RegistryWatcherRundown";

        private const int SessionBufferSizeMegabytes = 64;

        // The rundown session needs only the registry part.
        private const NtKeywords TraceFlags = NtKeywords.Registry;

        private static readonly TimeSpan RundownStartTimeout = TimeSpan.FromSeconds(5);

        private static readonly TimeSpan RundownTimeout = TimeSpan.FromSeconds(30);

        private readonly IHealthReporter _health;
        private readonly RegistryKcbCache _keyCache = new();
        private readonly KernelEventClock _clock = new();

        // Each session lists the running processes again.
        private volatile ProcessTracker _processes = new();
        private readonly ILogger _logger;

        private readonly IBuffer<RegistryChange> _messageStore;

        private readonly int _pid;

        private readonly Lock _listingLock = new();
        private readonly Lock _sessionLock = new();
        private readonly Settings _settings;
        private readonly ISnapshotCoordinator _snapshots;
        private bool _disposedValue;
        private long _reportedEventsLost;
        private TraceEventSession? _session;

        public RegistryMonitorJob(ILogger logger, IBuffer<RegistryChange> regStore, Settings settings, ISnapshotCoordinator snapshots,
            IHealthReporter health)
        {
            _logger = logger;
            _pid = Environment.ProcessId;
            _messageStore = regStore;
            _settings = settings;
            _snapshots = snapshots;
            _health = health;
        }

        /// <summary>
        ///     Start monitoring selected Registry keys
        /// </summary>
        public Task RunAsync(CancellationToken cancellationToken) => RunAsync(null, cancellationToken);

        public async Task RunAsync(Action? sourceStarted, CancellationToken cancellationToken)
        {
            CleanupExistingSession();
            using var session = CreateSession();

            // The main session already buffers events, so no handle can appear unseen in between.
            // The caller holds the lifecycle lock until the first await, so the wait must not block it.
            await Task.Run(() => SeedKeyCache(cancellationToken), cancellationToken);
            lock (_sessionLock)
            {
                _session = session;
            }

            try
            {
                await using var cancellationRegistration = cancellationToken.Register(() => session.Stop());
                _logger.LogInformation("Started ETW session '{SessionName}' for Registry changes.", ETWSessionName);
                sourceStarted?.Invoke();
                await using var lossPoll = new Timer(_ => ReportEventLoss(session, cancellationToken), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
                await Task.Run(session.Source.Process, CancellationToken.None);
                ReportEventLoss(session, cancellationToken);
            }
            finally
            {
                lock (_sessionLock)
                {
                    if (ReferenceEquals(_session, session))
                    {
                        _session = null;
                    }
                }
            }
        }

        /// <summary>
        ///     Stop monitoring selected Registry keys
        /// </summary>
        /// <exception cref="AggregateException">
        /// </exception>
        private void CleanupExistingSession()
        {
            try
            {
                var activeSessions = TraceEventSession.GetActiveSessionNames();
                if (activeSessions.Contains(ETWSessionName))
                {
                    using var session = new TraceEventSession(ETWSessionName, TraceEventSessionOptions.Attach)
                    {
                        StopOnDispose = true
                    };
                    _logger.LogInformation("Cleaned up lingering ETW session 'RegistryWatcher' from a previous run.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error while checking or cleaning up lingering ETW session.");
            }
        }

        private TraceEventSession CreateSession()
        {
            var session = new TraceEventSession(ETWSessionName)
            {
                StopOnDispose = true,
                BufferSizeMB = SessionBufferSizeMegabytes
            };

            try
            {
                session.EnableKernelProvider(TraceFlags | NtKeywords.Process);
                var kernel = new KernelTraceEventParser(
                    session.Source,
                    KernelTraceEventParser.ParserTrackingOptions.None);

                _processes = new ProcessTracker();
                _processes.Follow(kernel);
                kernel.RegistryKCBCreate += UpdateCache;
                kernel.RegistryKCBDelete += DeleteCache;
                var results = new RegistryCallResults();
                AddCallResults(session, results);
                kernel.RegistryCreate += data => ProcessChange(data, RegistryCall.CreateKey, results);
                kernel.RegistryDelete += data => ProcessChange(data, RegistryCall.DeleteKey, results);
                kernel.RegistrySetValue += data => ProcessChange(data, RegistryCall.SetValue, results);
                kernel.RegistryDeleteValue += data => ProcessChange(data, RegistryCall.DeleteValue, results);
                kernel.RegistrySetInformation += data => ProcessChange(data, RegistryCall.SetInformation, results);
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        private void ProcessChange(RegistryTraceData data, RegistryCall call, RegistryCallResults results)
        {
            var endedAt = data.TimeStampRelativeMSec;
            if (!results.ChangedNothing(data.ThreadID, call, endedAt - data.ElapsedTimeMSec, endedAt,
                out var written))
            {
                ProcessEvent(data, written);
            }
        }

        private void AddCallResults(TraceEventSession session, RegistryCallResults results)
        {
            try
            {
                session.EnableProvider(RegistryCallResults.Provider, TraceEventLevel.Verbose,
                    RegistryCallResults.Keywords);
                session.Source.Dynamic.All += data =>
                {
                    if (data.ProviderGuid != RegistryCallResults.Provider)
                    {
                        return;
                    }

                    var call = (RegistryCall)(int)data.ID;
                    var detail = call switch
                    {
                        RegistryCall.CreateKey => "Disposition",
                        RegistryCall.SetInformation => "InfoClass",
                        RegistryCall.DeleteKey or RegistryCall.DeleteValue or RegistryCall.SetValue => string.Empty,
                        _ => null
                    };
                    if (detail is not null)
                    {
                        results.Record(data.ThreadID, call, data.TimeStampRelativeMSec,
                            Convert.ToInt64(data.PayloadByName("Status"), CultureInfo.InvariantCulture),
                            detail.Length == 0 ? null : Convert.ToInt64(data.PayloadByName(detail), CultureInfo.InvariantCulture),
                            call == RegistryCall.SetValue ? ReadWrite(data) : null);
                    }
                };
            }
            catch (Exception ex)
            {
                // Too many findings are better than none.
                _logger.LogWarning(ex, "Registry calls that change nothing can be reported as changes.");
                return;
            }

            try
            {
                RegistryValueCapture.Enable(session.SessionName, RegistryCallResults.Provider, RegistryCallResults.Keywords);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Registry value data is read after the change and can already be newer.");
            }
        }

        private static RegistryValueWrite ReadWrite(TraceEvent data) => new(
            Convert.ToInt32(data.PayloadByName("Type"), CultureInfo.InvariantCulture),
            Convert.ToInt32(data.PayloadByName("DataSize"), CultureInfo.InvariantCulture),
            data.PayloadByName("CapturedData") as byte[] ?? []);

        private void DeleteCache(RegistryTraceData data) =>
            _keyCache.Remove(data.KeyHandle);

        private string GetFullKeyName(ulong keyHandle, string eventKeyName, string eventValueName) =>
            RegistryLinks.ToCommonPath(CombineFullKeyName(
                keyHandle != 0 && _keyCache.TryGet(keyHandle, out var keyName) ? keyName : null,
                eventKeyName, eventValueName));

        internal static string CombineFullKeyName(string? cachedKeyName, string? eventKeyName,
            string? eventValueName)
        {
            var segmentCount = CountSegments(cachedKeyName, eventKeyName, eventValueName);
            if (segmentCount == 0)
            {
                return string.Empty;
            }

            var length = GetSegmentLength(cachedKeyName) + GetSegmentLength(eventKeyName) +
                         GetSegmentLength(eventValueName) + segmentCount - 1;
            var fullName = string.Create(length, (cachedKeyName, eventKeyName, eventValueName),
                static (destination, segments) =>
                {
                    var written = 0;
                    AppendSegment(destination, ref written, segments.cachedKeyName);
                    AppendSegment(destination, ref written, segments.eventKeyName);
                    AppendSegment(destination, ref written, segments.eventValueName);
                });

            return NormalizeRegistryHivePrefixes(fullName);
        }

        private static int CountSegments(string? cachedKeyName, string? eventKeyName, string? eventValueName) =>
            (string.IsNullOrWhiteSpace(cachedKeyName) ? 0 : 1) +
            (string.IsNullOrWhiteSpace(eventKeyName) ? 0 : 1) +
            (string.IsNullOrWhiteSpace(eventValueName) ? 0 : 1);

        private static int GetSegmentLength(string? value) =>
            string.IsNullOrWhiteSpace(value) ? 0 : value.Length;

        private static void AppendSegment(Span<char> destination, ref int written, string? segment)
        {
            if (string.IsNullOrWhiteSpace(segment))
            {
                return;
            }

            if (written > 0)
            {
                destination[written++] = '\\';
            }

            segment.AsSpan().CopyTo(destination[written..]);
            written += segment.Length;
        }

        private static string NormalizeRegistryHivePrefixes(string fullName)
        {
            const string machinePrefix = "\\REGISTRY\\MACHINE";
            const string userPrefix = "\\REGISTRY\\USER";
            const string machineReplacement = "HKEY_LOCAL_MACHINE";
            const string userReplacement = "HKEY_USERS";

            var source = fullName.AsSpan();
            var normalizedLength = NormalizedLength(source, machinePrefix, machineReplacement,
                userPrefix, userReplacement);
            if (normalizedLength == source.Length)
            {
                return fullName;
            }

            return string.Create(normalizedLength, fullName, static (destination, value) =>
            {
                const string machinePrefix = "\\REGISTRY\\MACHINE";
                const string userPrefix = "\\REGISTRY\\USER";
                const string machineReplacement = "HKEY_LOCAL_MACHINE";
                const string userReplacement = "HKEY_USERS";

                var source = value.AsSpan();
                var written = 0;
                for (var index = 0; index < source.Length;)
                {
                    if (source[index] == '\\' &&
                        source[index..].StartsWith(machinePrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        machineReplacement.AsSpan().CopyTo(destination[written..]);
                        written += machineReplacement.Length;
                        index += machinePrefix.Length;
                    }
                    else if (source[index] == '\\' &&
                             source[index..].StartsWith(userPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        userReplacement.AsSpan().CopyTo(destination[written..]);
                        written += userReplacement.Length;
                        index += userPrefix.Length;
                    }
                    else
                    {
                        destination[written++] = source[index++];
                    }
                }
            });
        }

        private static int NormalizedLength(ReadOnlySpan<char> source, string machinePrefix,
            string machineReplacement, string userPrefix, string userReplacement)
        {
            var length = 0;
            for (var index = 0; index < source.Length;)
            {
                if (source[index] == '\\' &&
                    source[index..].StartsWith(machinePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    length += machineReplacement.Length;
                    index += machinePrefix.Length;
                }
                else if (source[index] == '\\' &&
                         source[index..].StartsWith(userPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    length += userReplacement.Length;
                    index += userPrefix.Length;
                }
                else
                {
                    length++;
                    index++;
                }
            }

            return length;
        }

        private bool IsMonitoredEvent(EffectiveSettings configuration, string keyName, int pid)
        {
            if (pid == _pid || pid == -1)
            {
                return false;
            }

            if (string.IsNullOrEmpty(keyName))
            {
                return false;
            }

            return configuration.IsMonitoredKey(keyName);
        }

        private void ProcessEvent(RegistryTraceData ev, RegistryValueWrite? written)
        {
            try
            {
                var keyName = GetFullKeyName(ev.KeyHandle, ev.KeyName, ev.ValueName);
                var configuration = _settings.Capture();

                if (IsMonitoredEvent(configuration, keyName, ev.ProcessID))
                {
                    Debug.WriteLine($"Processing event: {ev.EventName} for {keyName}");
                    var change = new RegistryChange(ev, keyName, written, _processes, _clock.GetTime(ev))
                    {
                        ScopeHash = configuration.ScopeHash
                    };

                    _messageStore.Add(change);
                }
            }
            catch (Exception ex)
            {
                ex.Log(_logger);
            }
        }

        private void ReportEventLoss(TraceEventSession session, CancellationToken cancellationToken)
        {
            var total = session.Source.EventsLost;
            var previous = Interlocked.Exchange(ref _reportedEventsLost, total);
            if (total > previous)
            {
                // Loss can include a KCB delete. Discard potentially stale handle bindings;
                // the snapshot requested below is the authoritative recovery path.
                _keyCache.Clear();
                _processes.EventsLost();
                try
                {
                    SeedKeyCache(cancellationToken);
                }
                catch (OperationCanceledException)
                { /* Monitoring is stopping, but the loss is still reported. */ }

                _health.CoverageGap("RegistryETW", "ConfiguredRegistryKeys", "EventsLost", total - previous);
                _snapshots.RequestRegistrySnapshot("Registry ETW events lost", "ConfiguredRegistryKeys");
            }
        }

        /// <summary>Learns the paths of all keys that are currently open.</summary>
        /// <remarks>
        /// ETW names keys that were open before a session started only when that session stops, so a
        /// second, short session is stopped at once to get them. The HKLM and HKCU root handles are
        /// always among these keys. Without them, a change made relative to a root handle has no
        /// absolute path, cannot be matched to the monitored scope, and is dropped.
        /// </remarks>
        private void SeedKeyCache(CancellationToken cancellationToken)
        {
            // Listings share one session name and one record of live changes, so they must not overlap.
            lock (_listingLock)
            {
                ListOpenKeys(cancellationToken);
            }
        }

        private void ListOpenKeys(CancellationToken cancellationToken)
        {
            try
            {
                _keyCache.BeginListing();
                using var rundown = new TraceEventSession(RundownSessionName)
                {
                    StopOnDispose = true,
                    BufferSizeMB = SessionBufferSizeMegabytes
                };
                rundown.EnableKernelProvider(TraceFlags);
                var kernel = new KernelTraceEventParser(rundown.Source,
                    KernelTraceEventParser.ParserTrackingOptions.None);
                var openKeys = new List<KeyValuePair<ulong, string>>();
                kernel.RegistryKCBRundownEnd += data => openKeys.Add(new(data.KeyHandle, data.KeyName));

                // The keys arrive when the session stops, so its events must already be read by then.
                // The first event of any kind proves that. A silent host is only delayed.
                var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                rundown.Source.AllEvents += _ => reading.TrySetResult();
                var processing = Task.Run(rundown.Source.Process, CancellationToken.None);
                _ = reading.Task.Wait(RundownStartTimeout, cancellationToken);
                rundown.Stop();
                if (!processing.Wait(RundownTimeout, cancellationToken))
                {
                    throw new TimeoutException("The registry key rundown did not finish.");
                }

                // The root keys are always open, so an empty list means that the rundown was missed.
                if (openKeys.Count == 0)
                {
                    throw new InvalidOperationException("The registry key rundown was empty.");
                }

                _keyCache.Seed(openKeys);
                _logger.LogInformation("Resolved {KeyCount} registry keys that were already open.", openKeys.Count);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Could not list open registry keys. Live registry changes may be missed until the next snapshot.");
            }
            finally
            {
                _keyCache.EndListing();
            }
        }

        private void UpdateCache(RegistryTraceData data) =>
                                                    _keyCache.Update(data.KeyHandle, data.KeyName);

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
                    TraceEventSession? session;
                    lock (_sessionLock)
                    {
                        session = _session;
                    }

                    session?.Stop();
                }

                _disposedValue = true;
            }
        }

        #endregion Dispose
    }
}
