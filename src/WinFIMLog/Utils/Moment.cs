using System;
using System.Diagnostics;

namespace WinFIMLog.Utils
{
    /// <summary>A point in time on both clocks.</summary>
    /// <param name="Utc">The system clock, for people and other computers. It can be set at any time.</param>
    /// <param name="Counter">
    /// Time since Windows started, including sleep. Nobody can set it, so only this value may be used to
    /// calculate how long something took and what came first.
    /// </param>
    public readonly record struct Moment(DateTimeOffset Utc, TimeSpan Counter)
    {
        public static Moment Now => new(DateTimeOffset.UtcNow, CounterNow);

        public static TimeSpan CounterNow => Stopwatch.GetElapsedTime(0);
    }
}
