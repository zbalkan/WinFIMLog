using System;
using System.Collections.Generic;
using System.Threading;

namespace WinFIMLog.Jobs
{
    /// <summary>Remembers the paths of open registry keys, because events name only the handle.</summary>
    /// <remarks>
    /// The event for a closed key can be lost, so the cache needs a bound. The mappings are in two
    /// generations. When the new one is full, it replaces the old one, whose unused mappings are dropped.
    /// </remarks>
    internal sealed class RegistryKcbCache
    {
        private const int DefaultCapacity = 131_072;

        private readonly HashSet<ulong> _changedWhileListing = [];
        private int _capacity;
        private bool _listing;
        private Dictionary<ulong, string> _entries = [];
        private Dictionary<ulong, string> _olderEntries = [];
        private readonly Lock _lock = new();

        public RegistryKcbCache(int capacity = DefaultCapacity)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
            _capacity = capacity;
        }

        public void Clear()
        {
            lock (_lock)
            {
                _entries.Clear();
                _olderEntries.Clear();
            }
        }

        /// <summary>Starts to note live changes, which are newer than the listing passed to <see cref="Seed"/>.</summary>
        public void BeginListing()
        {
            lock (_lock)
            {
                _changedWhileListing.Clear();
                _listing = true;
            }
        }

        /// <summary>Stops noting live changes, also after a listing that failed.</summary>
        public void EndListing()
        {
            lock (_lock)
            {
                _listing = false;
                _changedWhileListing.Clear();
            }
        }

        public void Remove(ulong handle)
        {
            if (handle != 0)
            {
                lock (_lock)
                {
                    _entries.Remove(handle);
                    _olderEntries.Remove(handle);
                    NoteChange(handle);
                }
            }
        }

        /// <summary>Adds every key that is open on the host and raises the bound if it is too small for them.</summary>
        public void Seed(IReadOnlyCollection<KeyValuePair<ulong, string>> openKeys)
        {
            lock (_lock)
            {
                // Twice the number of open keys leaves room for keys that are opened later.
                _capacity = Math.Max(_capacity, checked(_entries.Count + _olderEntries.Count + openKeys.Count * 2));
                _listing = false;
                foreach (var (handle, path) in openKeys)
                {
                    if (!_changedWhileListing.Contains(handle))
                    {
                        Update(handle, path);
                    }
                }

                EndListing();
            }
        }

        public bool TryGet(ulong handle, out string path)
        {
            lock (_lock)
            {
                if (_entries.TryGetValue(handle, out path!))
                {
                    return true;
                }

                if (!_olderEntries.Remove(handle, out path!))
                {
                    return false;
                }

                Add(handle, path);
                return true;
            }
        }

        public void Update(ulong handle, string path)
        {
            if (handle == 0 || string.IsNullOrEmpty(path))
            {
                return;
            }

            lock (_lock)
            {
                _olderEntries.Remove(handle);
                Add(handle, path);
                NoteChange(handle);
            }
        }

        private void Add(ulong handle, string path)
        {
            if (_entries.Count >= Math.Max(1, _capacity / 2) && !_entries.ContainsKey(handle))
            {
                (_entries, _olderEntries) = (_olderEntries, _entries);
                _entries.Clear();
            }

            _entries[handle] = path;
        }

        private void NoteChange(ulong handle)
        {
            if (_listing)
            {
                _changedWhileListing.Add(handle);
            }
        }
    }
}
