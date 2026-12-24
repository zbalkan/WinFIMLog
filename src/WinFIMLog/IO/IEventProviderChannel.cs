using System;
using System.Collections.Generic;

namespace WinFIMLog.IO
{
    /// <summary>The Windows calls needed to write to, and read back from, the manifest channel.</summary>
    internal interface IEventProviderChannel
    {
        /// <summary>Writes one event, or throws when Windows reports that it was not accepted.</summary>
        void Write(ushort eventId, byte version, byte level, IReadOnlyList<string> values);

        /// <summary>Returns the record IDs of the events stored since the given time, newest first.</summary>
        IEnumerable<string> RecordIdsSince(DateTimeOffset time);
    }
}
