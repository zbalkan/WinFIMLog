using System;
using System.Collections.Concurrent;
using System.Diagnostics;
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
        private const string LegacySessionNamePrefix = "WinFIMLog-FileIO-";
        private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(50);
        private static readonly TimeSpan AttributionLifetime = TimeSpan.FromSeconds(10);

        private readonly ConcurrentDictionary<string, Attribution> _attributions =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly ILogger _logger;
        private readonly ProcessInstanceStore _processes = new();
        private readonly int _serviceProcessId = Environment.ProcessId;
        private readonly Settings _settings;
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

        internal bool TryGet(string path, out Attribution attribution)
        {
            if (_attributions.TryGetValue(path, out attribution!) &&
                DateTime.UtcNow - attribution.RecordedAt <= AttributionLifetime)
            {
                return true;
            }

            _attributions.TryRemove(path, out _);
            attribution = default;
            return false;
        }

        /// <summary>Whether a path belongs to the program named in a kernel event.</summary>
        internal static bool IsImageOf(string path, string? processName)
        {
            // Windows keeps at most 14 characters of a file name in the process object.
            const int truncatedLength = 14;
            var fileName = path.AsSpan(path.LastIndexOf('\\') + 1);
            return !string.IsNullOrEmpty(processName) &&
                (Path.GetFileNameWithoutExtension(fileName).Equals(processName, StringComparison.OrdinalIgnoreCase) ||
                 fileName.Equals(processName, StringComparison.OrdinalIgnoreCase) ||
                 (processName.Length >= truncatedLength && fileName.StartsWith(processName, StringComparison.OrdinalIgnoreCase)));
        }

        private static bool IsMutation(string opcodeName) => opcodeName is
            OpenOpcode or "Write" or "Delete" or "Rename" or "SetInfo" or "SetInformation";

        private void EndProcess(ProcessTraceData data) =>
            _processes.End(data.ProcessID, new DateTimeOffset(data.TimeStamp));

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
                session.Source.Kernel.ProcessStart += RecordProcess;
                session.Source.Kernel.ProcessDCStart += RecordProcess;
                session.Source.Kernel.ProcessStop += EndProcess;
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
                !IsMutation(data.OpcodeName))
            {
                return;
            }

            var path = data.PayloadByName("FileName") as string;
            var configuration = _settings.Capture();
            if (string.IsNullOrWhiteSpace(path) || !configuration.IsMonitoredPath(path))
            {
                return;
            }

            var isChange = !string.Equals(data.OpcodeName, OpenOpcode, StringComparison.Ordinal);
            if (!isChange && TryGet(path, out var known) &&
                (known.IsChange || known.Status == AttributionStatus.Attributed))
            {
                // Opening a file says little: a later reader must not replace who changed it.
                return;
            }

            var timestamp = new DateTimeOffset(data.TimeStamp);
            if (_processes.TryResolve(data.ProcessID, timestamp, out var process))
            {
                _attributions[path] = new Attribution(data.ProcessID, isChange, process.ProcessName,
                    DateTime.UtcNow, timestamp, process.Username, process.UserSid,
                    AttributionStatus.Attributed, null, process.Image);
                return;
            }

            _attributions[path] = _processes.RundownComplete
                ? new Attribution(data.ProcessID, isChange, data.ProcessName ?? string.Empty, DateTime.UtcNow,
                    timestamp, null, null, AttributionStatus.Unavailable, "ProcessInstanceNotFound")
                : new Attribution(data.ProcessID, isChange, string.Empty, DateTime.UtcNow,
                    timestamp, null, null, AttributionStatus.RundownMissing, "ProcessRundownMissing");
        }

        private void RecordProcess(ProcessTraceData data)
        {
            var sid = ProcessEventUser.ReadSid(data.EventData(), data.Version,
                name => IsImageOf(name, data.ProcessName));
            var username = sid is null ? null : SidUserInfoCache.GetName(sid);
            string? image = null;
            try
            {
                // The process can end before its event arrives, and Windows can reuse its ID. The open
                // handle keeps the ID from changing hands between the checks.
                using var process = Process.GetProcessById(data.ProcessID);
                _ = process.SafeHandle;
                var current = NativeMethods.GetProcessImagePath(data.ProcessID);
                if (current is null || !IsImageOf(current, data.ProcessName))
                {
                    throw new InvalidOperationException("The process could not be matched to its event.");
                }

                image = current;
                if (sid is null)
                {
                    var user = SidUserInfoCache.Get(process);
                    username = user.Username;
                    sid = user.SID;
                }
            }
            catch (Exception) { /* The kernel identity remains useful after process exit/access denial. */ }

            var wasRunning = string.Equals(data.OpcodeName, "DCStart", StringComparison.OrdinalIgnoreCase);
            _processes.Record(new ProcessInstanceEvidence(data.ProcessID, data.ProcessName ?? string.Empty,
                wasRunning ? DateTimeOffset.MinValue : new DateTimeOffset(data.TimeStamp), username, sid, image));
            if (wasRunning)
            {
                _processes.MarkRundownComplete();
            }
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
        // projection as a value in the coalescing dictionary avoids allocating one wrapper object
        // per FileIO event; adding a Channel/IAsyncEnumerable stage would instead retain events
        // and allocate queue nodes or async state while providing no additional backpressure to ETW.
        internal readonly record struct Attribution(
            int ProcessID,
            bool IsChange,
            string ProcessName,
            DateTime RecordedAt,
            DateTimeOffset SourceTimestamp,
            string? Username,
            string? UserSID,
            AttributionStatus Status,
            string? MissingReason,
            string? Image = null);
    }
}
