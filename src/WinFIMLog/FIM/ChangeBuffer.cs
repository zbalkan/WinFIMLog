using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace WinFIMLog.FIM
{
    /// <summary>Holds changes in the order in which they arrived until they are stored.</summary>
    /// <remarks>The stored state of an item is its last change, so the order must never be lost.</remarks>
    public sealed class ChangeBuffer<T> : IBuffer<T>
        where T : IChange
    {
        private readonly LinkedList<T> changes = new();
        private readonly Lock gate = new();

        public Task Add(T change)
        {
            ArgumentNullException.ThrowIfNull(change);
            lock (gate)
            {
                changes.AddLast(change);
            }

            return Task.CompletedTask;
        }

        public Task AddRange(IEnumerable<T> changes)
        {
            ArgumentNullException.ThrowIfNull(changes);
            lock (gate)
            {
                foreach (var change in changes)
                {
                    ArgumentNullException.ThrowIfNull(change);
                    this.changes.AddLast(change);
                }
            }

            return Task.CompletedTask;
        }

        public int Count()
        {
            lock (gate)
            {
                return changes.Count;
            }
        }

        public void Return(IReadOnlyList<T> batch)
        {
            ArgumentNullException.ThrowIfNull(batch);
            lock (gate)
            {
                for (var index = batch.Count - 1; index >= 0; index--)
                {
                    changes.AddFirst(batch[index]);
                }
            }
        }

        public List<T> Take(int count)
        {
            lock (gate)
            {
                var batch = new List<T>(Math.Min(count, changes.Count));
                while (batch.Count < count && changes.First is { } first)
                {
                    batch.Add(first.Value);
                    changes.RemoveFirst();
                }

                return batch;
            }
        }
    }
}
