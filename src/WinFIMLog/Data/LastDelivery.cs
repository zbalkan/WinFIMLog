using System;

namespace WinFIMLog.Data
{
    /// <summary>Remembers the time of the last delivered event, because the event itself is deleted.</summary>
    /// <remarks>At the start of the service, a clock that is behind this time was set back.</remarks>
    public sealed class LastDelivery
    {
        // There is only one.
        public int Id { get; set; } = 1;

        public DateTimeOffset CreatedAt { get; set; }
    }
}
