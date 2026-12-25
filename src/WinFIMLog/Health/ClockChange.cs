using System;

namespace WinFIMLog.Health
{
    /// <summary>The time zone setting of the computer.</summary>
    public sealed record TimeZoneState(string Name, int UtcOffsetMinutes);

    /// <summary>A change of the clock or of the time zone, with both sides of it.</summary>
    /// <param name="PreviousTime">
    /// What the clock would show now without the change. For a clock that is behind the recorded events, the
    /// time of the newest of them, because the length of the stop is unknown.
    /// </param>
    public sealed record ClockChange(string Reason, DateTimeOffset PreviousTime, DateTimeOffset CurrentTime,
        TimeZoneState PreviousZone, TimeZoneState CurrentZone)
    {
        internal const string BehindRecords = "ClockBehindRecordedEvents";
        internal const string ClockSet = "ClockSet";
        internal const string ZoneChanged = "TimeZoneChanged";
    }
}
