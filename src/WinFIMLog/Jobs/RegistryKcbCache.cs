using System;
using System.Collections.Generic;
using System.Threading;

namespace WinFIMLog.Jobs
{
    internal sealed class RegistryKcbCache
    {
        private const int DefaultCapacity = 131_072;

        private readonly HashSet<ulong> _changedWhileListing = [];
        private int _capacity;
        private bool _listing;
        private readonly Dictionary<ulong, string> _entries = [];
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
                _capacity = Math.Max(_capacity, checked(_entries.Count + openKeys.Count * 2));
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
                return _entries.TryGetValue(handle, out path!);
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
                if (!_entries.ContainsKey(handle) && _entries.Count >= _capacity)
                {
                    // KCB delete events can be lost. Bound retained mappings and evict one
                    // conservatively rather than allowing the cache to grow for process lifetime.
                    ulong evictedHandle;
                    using (var entries = _entries.GetEnumerator())
                    {
                        entries.MoveNext();
                        evictedHandle = entries.Current.Key;
                    }

                    _entries.Remove(evictedHandle);
                }

                _entries[handle] = path;
                NoteChange(handle);
            }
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
