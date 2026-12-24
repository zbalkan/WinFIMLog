using System;
using System.Collections.Generic;
using WinFIMLog.Events;

namespace WinFIMLog.IO
{
    internal interface IEventRecordWriter
    {
        /// <summary>Hands the record to Windows. Success does not mean that it was stored.</summary>
        void Write(EventContract record, bool error = false);

        /// <summary>Returns which of the records written since the given time are present in the log.</summary>
        IReadOnlySet<string> FindRecorded(IReadOnlyCollection<string> recordIds, DateTimeOffset writtenSince);
    }
}
