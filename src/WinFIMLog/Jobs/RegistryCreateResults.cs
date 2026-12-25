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

        // REG_CREATED_NEW_KEY
        private const long CreatedNewKey = 1;

        // One entry per thread, and the kernel event that follows removes it.
        private readonly Dictionary<int, (string Name, bool Created)> _results = [];

        internal void Record(int threadId, string name, long status, long disposition) =>
            _results[threadId] = (name, status == 0 && disposition == CreatedNewKey);

        /// <summary>
        /// Whether the call is known to have left no new key. Without a matching result this is false,
        /// so a creation is never dropped for lack of evidence.
        /// </summary>
        internal bool CreatedNothing(int threadId, string name) =>
            _results.Remove(threadId, out var result) && !result.Created &&
            string.Equals(result.Name, name, StringComparison.OrdinalIgnoreCase);
    }
}
