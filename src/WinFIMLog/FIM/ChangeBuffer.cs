using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WinFIMLog.FIM
{
    /// <summary>Holds changes in the order in which they arrived until they are stored.</summary>
    /// <remarks>The stored state of an item is its last change, so the order must never be lost.</remarks>
    public sealed class ChangeBuffer<T> : IBuffer<T>
        where T : Change
    {
        private readonly Queue<T> changes = new();
        private readonly Lock gate = new();

        public Task Add(T change)
        {
            ArgumentNullException.ThrowIfNull(change);
            lock (gate)
            {
                changes.Enqueue(change);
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

        public List<T> Peek(int count)
        {
            lock (gate)
            {
                return [.. changes.Take(count)];
            }
        }

        public void Remove(int count)
        {
            lock (gate)
            {
                for (var index = 0; index < count; index++)
                {
                    changes.Dequeue();
                }
            }
        }
    }
}
