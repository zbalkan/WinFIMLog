using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Principal;

namespace WinFIMLog.Utils
{
    /// <summary>
    /// Caches user information by security identifier. A SID can be shared by many short-lived
    /// processes, so keying the cache by process would duplicate the same principal information.
    /// </summary>
    internal static class SidUserInfoCache
    {
        private static readonly ConcurrentDictionary<string, CacheEntry> Entries =
            new(StringComparer.OrdinalIgnoreCase);

        private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

        // Asking an unreachable domain can take seconds, so a failed lookup is not repeated at once.
        private static readonly TimeSpan FailureLifetime = TimeSpan.FromMinutes(1);

        internal static UserInformation Get(Process process)
        {
            ArgumentNullException.ThrowIfNull(process);

            using var owner = process.Owner();
            var sid = owner.User?.Value;
            var now = Moment.CounterNow;
            if (sid != null && Entries.TryGetValue(sid, out var cached) && cached.ExpiresAt > now)
            {
                return cached.User;
            }

            var user = new UserInformation(sid, owner.Name);

            if (sid != null)
            {
                Entries[sid] = new CacheEntry(user, now.Add(Lifetime));
                RemoveExpiredEntries(now);
            }

            return user;
        }

        /// <summary>Finds the account name of a SID, or null when Windows cannot name it.</summary>
        internal static string? GetName(string sid)
        {
            var now = Moment.CounterNow;
            if (Entries.TryGetValue(sid, out var cached) && cached.ExpiresAt > now)
            {
                return cached.User.Username;
            }

            string? name = null;
            try
            {
                name = new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value;
            }
            catch (Exception)
            { /* A deleted account or an unreachable domain. The SID still identifies the user. */ }

            now = Moment.CounterNow;
            Entries[sid] = new CacheEntry(new UserInformation(sid, name),
                now.Add(name is null ? FailureLifetime : Lifetime));
            RemoveExpiredEntries(now);
            return name;
        }

        private static void RemoveExpiredEntries(TimeSpan now)
        {
            if (Entries.Count < 1024)
            {
                return;
            }

            foreach (var entry in Entries)
            {
                if (entry.Value.ExpiresAt <= now)
                {
                    Entries.TryRemove(entry.Key, out _);
                }
            }
        }

        private sealed record CacheEntry(UserInformation User, TimeSpan ExpiresAt);
    }

    internal sealed record UserInformation(string? SID, string? Username);
}
