using System;

namespace WinFIMLog.FIM
{
    /// <summary>When a change happened, and how that is known.</summary>
    internal readonly record struct EventTime(DateTimeOffset Utc, string Source)
    {
        /// <summary>Windows recorded the time together with the change.</summary>
        internal const string Kernel = "KernelEvent";

        /// <summary>Windows notified WinFIMLog at this time, shortly after the change.</summary>
        internal const string Notification = "Notification";

        /// <summary>NTFS recorded the time in its change journal. WinFIMLog read it later, after a gap.</summary>
        internal const string Journal = "ChangeJournal";

        /// <summary>A baseline found the change at this time. The change itself can be much older.</summary>
        internal const string Detection = "Detection";

        // The clocks agree within milliseconds, and events wait seconds, or minutes on a busy host.
        private static readonly TimeSpan MaximumLead = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan MaximumDelay = TimeSpan.FromHours(1);

        /// <summary>Uses the kernel's time unless it cannot be right, and otherwise the time of arrival.</summary>
        internal static EventTime Choose(DateTimeOffset kernel, DateTimeOffset received) =>
            kernel <= received + MaximumLead && kernel >= received - MaximumDelay
                ? new(kernel, Kernel) : new(received, Notification);
    }
}
