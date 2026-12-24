using System;
using System.Collections.Generic;
using WinFIMLog.Events;

namespace WinFIMLog.IO
{
    internal interface IEventRecordWriter
    {
        void Write(EventContract record, bool error = false);

        /// <summary>Whether a successful write still has to be checked with <see cref="FindRecorded"/>.</summary>
        bool NeedsConfirmation(EventContract record) => false;

        /// <summary>Returns which of the written records are present in the log.</summary>
        IReadOnlySet<string> FindRecorded(IReadOnlyCollection<string> recordIds) =>
            throw new NotSupportedException("This writer records events synchronously.");
    }
}
