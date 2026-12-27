using System;
using System.Collections.Generic;
using LiteDB;

namespace WinFIMLog.Data
{
    /// <summary>The latest state of each item while a batch of changes is processed in order.</summary>
    /// <remarks>
    /// The database holds the state before the batch. Changes of the batch are kept here until they
    /// are saved, so that each change is compared with the one just before it.
    /// </remarks>
    internal sealed class LatestStates(ILiteCollection<LatestState> stored)
    {
        private readonly Dictionary<string, LatestState?> updated = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Returns the latest state, or null if the item is not known.</summary>
        public LatestState? Find(string entity) =>
            updated.TryGetValue(entity, out var state) ? state : stored.FindById(LatestState.KeyOf(entity));

        /// <summary>Forgets an item, for example because it was renamed.</summary>
        public void Remove(string entity) => updated[entity] = null;

        public void Update(LatestState state) => updated[state.Entity] = state;

        /// <summary>Writes the latest states. It can be repeated after a failed transaction.</summary>
        public void Save()
        {
            foreach (var (entity, state) in updated)
            {
                if (state is null)
                {
                    stored.Delete(LatestState.KeyOf(entity));
                }
                else
                {
                    stored.Upsert(state);
                }
            }
        }
    }
}
