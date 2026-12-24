using System.Collections.Generic;
using WinFIMLog.Events;

namespace WinFIMLog.IO
{
    /// <summary>Sends record types with a manifest template to the provider and all others to the classic log.</summary>
    internal sealed class EventRecordRouter(IEventRecordWriter provider, IEventRecordWriter classic) : IEventRecordWriter
    {
        public void Write(EventContract record, bool error = false) => Select(record).Write(record, error);

        public bool NeedsConfirmation(EventContract record) => Select(record).NeedsConfirmation(record);

        // Only provider records need confirmation, so only they are looked up.
        public IReadOnlySet<string> FindRecorded(IReadOnlyCollection<string> recordIds) => provider.FindRecorded(recordIds);

        private IEventRecordWriter Select(EventContract record) =>
            EventSchemas.TryGetFields(record.RecordType, out _) ? provider : classic;
    }
}
