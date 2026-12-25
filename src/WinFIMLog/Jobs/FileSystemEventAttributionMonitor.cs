using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.Extensions.Logging;
using WinFIMLog.FIM;
using WinFIMLog.Utils;

namespace WinFIMLog.Jobs
{
    /// <summary>
    /// Correlates FileSystemWatcher notifications with the kernel FileIO event which caused them.
    /// FileSystemWatcher does not expose a process or security principal itself.
    /// </summary>
    internal sealed class FileSystemEventAttributionMonitor : IDisposable
    {
        // ETW sessions are machine-wide and survive an unclean process exit. Keep this name
        // stable so TraceEvent's create semantics replace an orphan instead of allocating a new
        // kernel logger on every service restart.
        internal static readonly string SessionName = "WinFIMLog-FileIO";

        // The kernel reports every open under this name, not only the creation of a file.
        private const string OpenOpcode = "Create";

        // FILE_DELETE_ON_CLOSE
        private const long DeleteOnClose = 0x1000;

        private const string LegacySessionNamePrefix = "WinFIMLog-FileIO-";
        private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(50);

        private readonly KernelEventClock _clock = new();
        private readonly FileChangeHistory _history = new();
        private readonly ILogger _logger;
        private readonly ProcessTracker _processes = new();
        private readonly int _serviceProcessId = Environment.ProcessId;
        private readonly Settings _settings;
        private long _eventsLost;
        private readonly ManualResetEventSlim _started = new(false);
        private volatile Marker? _marker;
        private TraceEventSession? _session;
        private Thread? _thread;

        internal FileSystemEventAttributionMonitor(ILogger logger, Settings settings)
        {
            _logger = logger;
            _settings = settings;
        }

        public void Dispose()
        {
            _session?.Stop();
            _thread?.Join(TimeSpan.FromSeconds(2));
            _thread = null;
            _started.Dispose();
        }

        internal static bool IsLegacySessionName(string sessionName)
        {
            if (!sessionName.StartsWith(LegacySessionNamePrefix, StringComparison.Ordinal))
            {
                return false;
            }

            return int.TryParse(sessionName.AsSpan(LegacySessionNamePrefix.Length), out var processId) &&
                   processId > 0;
        }

        internal void Start()
        {
            if (_thread != null)
            {
                return;
            }

            _thread = new Thread(Monitor)
            {
                IsBackground = true,
                Name = "File system ETW attribution"
            };
            _thread.Start();
            _started.Wait(TimeSpan.FromSeconds(2));
        }

        /// <summary>Finds who made the change of a notification.</summary>
        internal bool TryFind(RawFileSystemNotification change, out Attribution author, out string confidence,
            out string? doubt)
        {
            // Windows records a rename under the old name. A file that is moved out of the monitored
            // folders is reported as deleted.
            var wanted = change.OldPath is not null ? FileActions.Rename
                : change.Category == ChangeCategory.Deleted ? FileActions.Delete | FileActions.Rename
                : FileActions.Change;
            return _history.TryFind(change.OldPath ?? change.FullPath, wanted, change.CapturedAt.Counter, out author,
                out confidence, out doubt);
        }

        /// <summary>Call this after all notifications that arrived together were looked up.</summary>
        internal void CompleteBatch() => _history.CompleteBatch();

        private static FileActions GetActions(TraceEvent data) => data.OpcodeName switch
        {
            "Write" or "SetInfo" or "SetInformation" => FileActions.Change,
            "Rename" => FileActions.Rename,
            "Delete" => FileActions.Delete,
            // A program such as cmd deletes a file by opening it with this option. No other event follows.
            OpenOpcode when (Convert.ToInt64(data.PayloadByName("CreateOptions"), CultureInfo.InvariantCulture) & DeleteOnClose) != 0 =>
                FileActions.Delete,
            _ => FileActions.None
        };

        /// <summary>Waits until every file event from before this call has been processed.</summary>
        /// <remarks>
        /// Windows holds events back for up to a second, and a busy host adds to that. No fixed delay
        /// is right, so this opens a marker name and waits for the event of that open. The file does
        /// not exist and is not created.
        /// </remarks>
        internal async Task CatchUpAsync(TimeSpan timeout)
        {
            var session = _session;
            if (session is null)
            {
                return;
            }

            var marker = new Marker($"attribution-marker-{Guid.NewGuid():N}");
            _marker = marker;
            try
            {
                if (session.EventsLost is var lost && lost > _eventsLost)
                {
                    _eventsLost = lost;
                    _processes.EventsLost();
                }

                try
                {
                    using var handle = File.OpenHandle(
                        Path.Combine(Path.GetDirectoryName(_settings.DatabasePath)!, marker.Name));
                }
                catch (IOException)
                { /* Expected. Windows records the attempt. */ }

                var waited = Stopwatch.StartNew();
                while (!marker.Seen.Task.IsCompleted && waited.Elapsed < timeout)
                {
                    session.Flush();
                    await Task.WhenAny(marker.Seen.Task, Task.Delay(FlushInterval));
                }
            }
            catch (Exception exception)
            {
                // Attribution is optional evidence. The finding itself must still be reported.
                _logger.LogDebug(exception, "Could not wait for file attribution events.");
            }
            finally
            {
                _marker = null;
            }
        }

        private void Monitor()
        {
            try
            {
                RemoveLegacySessions();
                using var session = new TraceEventSession(SessionName, null);
                _session = session;
                _started.Set();
                session.StopOnDispose = true;
                session.EnableKernelProvider(KernelTraceEventParser.Keywords.FileIO |
                                             KernelTraceEventParser.Keywords.FileIOInit |
                                             KernelTraceEventParser.Keywords.Process);
                _processes.Follow(session.Source.Kernel);
                session.Source.Kernel.All += Record;
                // Enabling the kernel Process keyword supplies Process/DCStart rundown events
                // for processes which already exist. Do not call CaptureState here: that API
                // sends a user-mode provider control command, which the kernel system provider
                // rejects with E_INVALIDARG.
                session.Source.Process();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "File system user attribution through ETW is unavailable.");
            }
            finally
            {
                _started.Set();
                _session = null;
            }
        }

        private void Record(TraceEvent data)
        {
            if (data.ProcessID == _serviceProcessId)
            {
                if (_marker is { } marker && data.PayloadByName("FileName") is string opened &&
                    opened.EndsWith(marker.Name, StringComparison.OrdinalIgnoreCase))
                {
                    marker.Seen.TrySetResult();
                }

                return;
            }

            if (data.ProcessID <= 0 ||
                !string.Equals(data.TaskName, "FileIO", StringComparison.OrdinalIgnoreCase) ||
                !(data.OpcodeName is OpenOpcode or "Write" or "Delete" or "Rename" or "SetInfo" or "SetInformation"))
            {
                return;
            }

            var path = data.PayloadByName("FileName") as string;
            var configuration = _settings.Capture();
            if (string.IsNullOrWhiteSpace(path) || !configuration.IsMonitoredPath(path))
            {
                return;
            }

            var actions = GetActions(data);
            var now = Moment.CounterNow;
            if (actions == FileActions.None && _history.IsKnown(path, now))
            {
                return;
            }

            var (status, missingReason, process) = _processes.Resolve(data);
            _history.Record(path, actions, new Attribution(data.ProcessID,
                process?.ProcessName ?? (status == AttributionStatus.Unavailable ? data.ProcessName : null) ?? string.Empty,
                _clock.GetTime(data).Utc, process?.Username, process?.UserSid, status, missingReason, process?.Image,
                process?.StartedAt), now);
        }

        private void RemoveLegacySessions()
        {
            // Versions which included the process ID in the session name could strand one
            // kernel logger per crash. Reclaim only that application-owned legacy namespace.
            foreach (var activeSessionName in TraceEventSession.GetActiveSessionNames())
            {
                if (!IsLegacySessionName(activeSessionName))
                {
                    continue;
                }

                try
                {
                    using var legacySession = TraceEventSession.GetActiveSession(activeSessionName);
                    legacySession?.Stop();
                    _logger.LogInformation("Removed orphaned file attribution ETW session {SessionName}.",
                        activeSessionName);
                }
                catch (Exception ex)
                {
                    // Failure to remove one logger should not prevent the stable session from
                    // replacing its own orphan or obscure the actual startup failure.
                    _logger.LogWarning(ex, "Could not remove legacy file attribution ETW session {SessionName}.",
                        activeSessionName);
                }
            }
        }

        private sealed record Marker(string Name)
        {
            internal TaskCompletionSource Seen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        // TraceEventSource is already a synchronous, forward-only stream. Keeping its small
        // projection as a value in the history of each file avoids allocating one wrapper object
        // per FileIO event; adding a Channel/IAsyncEnumerable stage would instead retain events
        // and allocate queue nodes or async state while providing no additional backpressure to ETW.
        internal readonly record struct Attribution(
            int ProcessID,
            string ProcessName,
            DateTimeOffset SourceTimestamp,
            string? Username,
            string? UserSID,
            AttributionStatus Status,
            string? MissingReason,
            string? Image = null,
            TimeSpan? ProcessStartedAt = null)
        {
            /// <summary>Windows reuses process IDs, so the ID alone does not identify a process.</summary>
            internal bool IsSameProcess(Attribution other) =>
                ProcessID == other.ProcessID && ProcessStartedAt == other.ProcessStartedAt;
        }
    }
}
