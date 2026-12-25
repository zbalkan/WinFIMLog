using System;
using System.Collections.Generic;

namespace WinFIMLog.Jobs
{
    /// <summary>Tells the creation of a registry key from the opening of an existing one.</summary>
    /// <remarks>
    /// Programs use one call for both, and the kernel event of that call shows neither the difference
    /// nor a refusal. The registry provider does. In the same session, its event comes directly before
    /// the kernel event, from the same thread and with the same name.
    /// Not thread-safe: all events of a session arrive on one thread.
    /// </remarks>
    internal sealed class RegistryCreateResults
    {
        internal static readonly Guid Provider = new("70EB4F03-C1DE-4F73-A051-33D13D5413BD");
        internal const ulong CreateKeyKeyword = 0x1000;
        internal const int CreateKeyEvent = 1;

        // REG_OPENED_EXISTING_KEY
        private const long OpenedExistingKey = 2;

        // One entry per thread, and the kernel event that follows removes it.
        private readonly Dictionary<int, (string Name, double At, bool CreatedNothing)> _results = [];

        /// <param name="at">Time of the result, in milliseconds since the session started.</param>
        internal void Record(int threadId, string name, double at, long status, long disposition) =>
            _results[threadId] = (name, at, (int)status < 0 || disposition == OpenedExistingKey);

        /// <summary>Whether the call is known to have left no new key.</summary>
        /// <remarks>
        /// Without a clear result of this very call this is false, so a creation is never dropped for
        /// lack of evidence. A result from before the call belongs to a call whose event was lost.
        /// </remarks>
        internal bool CreatedNothing(int threadId, string name, double callStartedAt) =>
            _results.Remove(threadId, out var result) && result.CreatedNothing && result.At >= callStartedAt &&
            string.Equals(result.Name, name, StringComparison.OrdinalIgnoreCase);
    }
}
