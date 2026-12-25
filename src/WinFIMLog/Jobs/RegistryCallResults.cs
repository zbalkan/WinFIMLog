using System;
using System.Collections.Generic;

namespace WinFIMLog.Jobs
{
    /// <summary>Registry calls whose result is needed, by their event ID in the registry provider.</summary>
    internal enum RegistryCall
    {
        CreateKey = 1,
        DeleteKey = 3,
        DeleteValue = 6,
        SetInformation = 11
    }

    /// <summary>Finds registry calls that changed nothing.</summary>
    /// <remarks>
    /// The kernel event of a call shows a refused call as successful. It also doesn't show whether a key
    /// was created or only opened. The registry provider does. In the same session, its event comes
    /// directly before the kernel event and from the same thread.
    /// The key names are not compared, because they differ when the path contains a registry link such as
    /// CurrentControlSet. A thread makes one call at a time, so the time of the call is enough.
    /// Not thread-safe: all events of a session arrive on one thread.
    /// </remarks>
    internal sealed class RegistryCallResults
    {
        internal static readonly Guid Provider = new("70EB4F03-C1DE-4F73-A051-33D13D5413BD");

        // SetInformation, DeleteValue, CreateKey and DeleteKey.
        internal const ulong Keywords = 0x40 | 0x200 | 0x1000 | 0x4000;

        // REG_OPENED_EXISTING_KEY
        private const long OpenedExistingKey = 2;

        // KeySetHandleTagsInformation: belongs to the open handle and is not stored in the registry.
        private const long HandleTags = 5;

        // One entry per thread. Following a link gives several results, of which the last one counts.
        private readonly Dictionary<int, (RegistryCall Call, double At, bool ChangedNothing)> _results = [];

        /// <param name="at">Time of the result, in milliseconds since the session started.</param>
        /// <param name="detail">The disposition of a creation, or the kind of information that was set.</param>
        internal void Record(int threadId, RegistryCall call, double at, long status, long? detail) =>
            _results[threadId] = (call, at, (int)status < 0 ||
                (call == RegistryCall.CreateKey && detail == OpenedExistingKey) ||
                (call == RegistryCall.SetInformation && detail == HandleTags));

        /// <summary>Whether the call is known to have changed nothing.</summary>
        /// <remarks>
        /// Without a clear result of this very call this is false, so a change is never dropped for lack
        /// of evidence. A result from before or after the call belongs to another call.
        /// </remarks>
        internal bool ChangedNothing(int threadId, RegistryCall call, double startedAt, double endedAt) =>
            _results.Remove(threadId, out var result) && result.ChangedNothing && result.Call == call &&
            result.At >= startedAt && result.At <= endedAt;
    }
}
