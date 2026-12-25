using System;
using System.Collections.Concurrent;

namespace WinFIMLog.FIM
{
    /// <summary>
    /// Reuse-safe process index populated by kernel process start, stop and rundown events.
    /// A PID is deliberately never accepted as an identity on its own.
    /// </summary>
    /// <remarks>
    /// Kernel process and file events carry no unique process number. They come from one session
    /// with one clock, so a PID together with a time identifies one process.
    /// </remarks>
    public sealed class ProcessInstanceStore
    {
        // Windows reuses process IDs, so keeping the last process of each ID stays bounded.
        private readonly ConcurrentDictionary<int, ProcessInstanceEvidence> instances = new();

        public bool RundownComplete { get; private set; }

        /// <summary>Ends a process. It stays available for file events from before its end.</summary>
        public void End(int processId, TimeSpan endedAt)
        {
            if (instances.TryGetValue(processId, out var instance) && instance.EndedAt is null &&
                instance.StartedAt <= endedAt)
            {
                instances[processId] = instance with { EndedAt = endedAt };
            }
        }

        /// <summary>Notes that events were lost. A known process can have ended, and its ID can be reused.</summary>
        public void MarkUncertain()
        {
            foreach (var (processId, instance) in instances)
            {
                // Fails when a new process was recorded in the meantime, which is then certain.
                instances.TryUpdate(processId, instance with { Uncertain = true }, instance);
            }
        }

        public void MarkRundownComplete() => RundownComplete = true;

        public void Record(ProcessInstanceEvidence evidence) => instances[evidence.ProcessId] = evidence;

        /// <summary>Finds the process that had the ID at the given time.</summary>
        public bool TryResolve(int processId, TimeSpan at, out ProcessInstanceEvidence evidence) =>
            instances.TryGetValue(processId, out evidence!) &&
            evidence.StartedAt <= at && (evidence.EndedAt is not { } end || at <= end);
    }

    /// <remarks>Times count from the start of the event session.</remarks>
    /// <param name="StartedAt">
    /// Start of the process, or the lowest time for one that was already running when tracing started.
    /// </param>
    public sealed record ProcessInstanceEvidence(
        int ProcessId,
        string ProcessName,
        TimeSpan StartedAt,
        string? Username = null,
        string? UserSid = null,
        string? Image = null,
        TimeSpan? EndedAt = null,
        bool Uncertain = false);
}
