using System;
using System.Collections.Generic;
using WinFIMLog.Health;
using WinFIMLog.Utils;

namespace WinFIMLog.Jobs
{
    /// <summary>Finds changes of the system clock by comparing it with a counter that nobody can set.</summary>
    /// <remarks>Time services correct small errors gradually. Such corrections are not reported.</remarks>
    internal sealed class ClockWatch(Moment start, TimeZoneState startZone)
    {
        internal static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(1);

        private Moment _last = start;
        private TimeZoneState _zone = startZone;

        internal IEnumerable<ClockChange> Observe(Moment now, TimeZoneState zone)
        {
            var expected = _last.Utc + (now.Counter - _last.Counter);
            var changes = new List<ClockChange>();
            if ((now.Utc - expected).Duration() > Tolerance)
            {
                changes.Add(new(ClockChange.ClockSet, expected, now.Utc, _zone, zone));
            }

            // This includes the start and end of daylight saving time.
            if (zone != _zone)
            {
                changes.Add(new(ClockChange.ZoneChanged, expected, now.Utc, _zone, zone));
            }

            _last = now;
            _zone = zone;
            return changes;
        }

        /// <summary>Finds a clock that was set back while the service was stopped.</summary>
        /// <param name="newestRecord">Time of the newest event that the service has recorded.</param>
        internal static ClockChange? BehindRecords(Moment now, DateTimeOffset? newestRecord, TimeZoneState zone) =>
            newestRecord is { } newest && newest > now.Utc + Tolerance
                ? new(ClockChange.BehindRecords, newest, now.Utc, zone, zone) : null;
    }
}
