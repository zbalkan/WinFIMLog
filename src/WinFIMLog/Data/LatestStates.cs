using System;
using System.Collections.Generic;
using LiteDB;
using WinFIMLog.FIM;

namespace WinFIMLog.Data
{
    /// <summary>The latest state of each item while a batch of changes is processed in order.</summary>
    /// <remarks>
    /// The database holds the state before the batch. Changes of the batch are kept here until they
    /// are saved, so that each change is compared with the one just before it.
    /// </remarks>
    internal sealed class LatestStates<T>(ILiteCollection<T> stored)
        where T : Change
    {
        private readonly Dictionary<string, T?> updated = new(StringComparer.Ordinal);

        /// <summary>Returns the latest state, or null if the item is not known.</summary>
        public T? Find(string entity)
        {
            var key = LiteDbContext.NormalizeEntity(entity);
            return updated.TryGetValue(key, out var state) ? state : FindStored(key);
        }

        /// <summary>Forgets an item, for example because it was renamed.</summary>
        public void Remove(string entity) => updated[LiteDbContext.NormalizeEntity(entity)] = null;

        public void Update(T state)
        {
            state.NormalizedEntity = LiteDbContext.NormalizeEntity(state.Entity);
            updated[state.NormalizedEntity] = state;
        }

        /// <summary>Writes the latest states. It can be repeated after a failed transaction.</summary>
        public void Save()
        {
            foreach (var (key, state) in updated)
            {
                if (FindStored(key) is { } previous)
                {
                    stored.Delete(previous.Id);
                }

                if (state is not null)
                {
                    stored.Insert(state);
                }
            }
        }

        private T? FindStored(string key) => stored.FindOne("$.NormalizedEntity = @0", key);
    }
}
