using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using WinFIMLog.FIM;
using WinFIMLog.Utils;

namespace WinFIMLog.Jobs
{
    /// <summary>Knows which process had an ID at the time of an event of the same kernel session.</summary>
    /// <remarks>
    /// Asking Windows about the ID after the event would miss programs that have ended, and could name
    /// another program that received the ID in the meantime.
    /// </remarks>
    internal sealed class ProcessTracker
    {
        internal const string Method = "KernelETWProcessLifetime";

        private readonly ProcessInstanceStore _processes = new();

        /// <summary>The session must have the Process keyword, which also lists the running processes.</summary>
        internal void Follow(KernelTraceEventParser kernel)
        {
            kernel.ProcessStart += Record;
            kernel.ProcessDCStart += Record;
            kernel.ProcessStop += End;
        }

        /// <summary>Call this when the session has lost events.</summary>
        internal void EventsLost() => _processes.MarkUncertain();

        /// <returns>For an attributed event, a reason means that the process is not certain.</returns>
        internal (AttributionStatus Status, string? MissingReason, ProcessInstanceEvidence? Process) Resolve(
            TraceEvent data)
        {
            if (_processes.TryResolve(data.ProcessID, SessionTime(data), out var process))
            {
                return (AttributionStatus.Attributed, process.Uncertain ? "KernelEventsLost" : null, process);
            }

            return _processes.RundownComplete
                ? (AttributionStatus.Unavailable, "ProcessInstanceNotFound", null)
                : (AttributionStatus.RundownMissing, "ProcessRundownMissing", null);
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

        private void End(ProcessTraceData data) =>
            _processes.End(data.ProcessID, SessionTime(data));

        // Unlike the time of day, this never jumps.
        private static TimeSpan SessionTime(TraceEvent data) => TimeSpan.FromMilliseconds(data.TimeStampRelativeMSec);

        private void Record(ProcessTraceData data)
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
                wasRunning ? TimeSpan.MinValue : SessionTime(data), username, sid, image));
            if (wasRunning)
            {
                _processes.MarkRundownComplete();
            }
        }
    }
}
