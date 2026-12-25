using System;
using System.Diagnostics;
using Microsoft.Diagnostics.Tracing;
using WinFIMLog.FIM;

namespace WinFIMLog.Jobs
{
    /// <summary>Tells when a kernel event happened, in UTC by the current system clock.</summary>
    /// <remarks>
    /// Kernel events are stamped with a counter that no clock change touches. The event library relates
    /// it to the system clock only once, when the session starts. After that the two drift apart by
    /// seconds per day, and a clock that is set later is never noticed. This relates them again.
    /// Call it on the thread that delivers the events, because the library reads the relation there.
    /// </remarks>
    internal sealed class KernelEventClock
    {
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(20);

        private long _relatedAt;
        private DateTimeOffset _relatedUtc;

        internal EventTime GetTime(TraceEvent data)
        {
            var now = DateTimeOffset.UtcNow;
            if (MustRelate(now, _relatedUtc, Stopwatch.GetElapsedTime(_relatedAt)))
            {
                ((ETWTraceEventSource)data.Source).SynchronizeClock();
                _relatedAt = Stopwatch.GetTimestamp();
                _relatedUtc = now = DateTimeOffset.UtcNow;
            }

            // The library returns local time. It marks the repeated hour at the end of daylight saving
            // time, so the conversion back is exact.
            return EventTime.Choose(new DateTimeOffset(data.TimeStamp.ToUniversalTime()), now);
        }

        internal static bool MustRelate(DateTimeOffset now, DateTimeOffset relatedUtc, TimeSpan elapsed) =>
            elapsed >= Interval || (now - relatedUtc - elapsed).Duration() > Tolerance;
    }
}
