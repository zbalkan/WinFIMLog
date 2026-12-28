using System;

namespace WinFIMLog.Data
{
    /// <summary>The times that remain after the delivered events were deleted.</summary>
    /// <remarks>At the start of the service, a clock that is behind the latest event was set back.</remarks>
    public sealed class OutboxTimes
    {
        // There is only one record.
        public int Id { get; set; } = 1;

        /// <summary>The latest time of a delivered event.</summary>
        public DateTimeOffset? Delivered { get; set; }

        /// <summary>The latest time of an event for which a clock that was set back has been reported.</summary>
        public DateTimeOffset? Reported { get; set; }
    }
}
