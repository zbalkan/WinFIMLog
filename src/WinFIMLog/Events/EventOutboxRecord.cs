using System;
using System.Collections.Generic;

namespace WinFIMLog.Events
{
    public sealed class EventOutboxRecord
    {
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset? DeliveredAt { get; set; }
        public int DeliveryAttempts { get; set; }
        public bool Error { get; set; }
        public ushort EventId { get; set; }
        public Dictionary<string, object?> Fields { get; set; } = [];
        public string Id { get; set; } = string.Empty;
        public string? LastError { get; set; }
        public DateTimeOffset NextAttemptAt { get; set; }

        /// <summary>When it happened, as ticks because the database cuts times to milliseconds.</summary>
        public long OccurredAtUtcTicks { get; set; }
        public string RecordType { get; set; } = string.Empty;
        public int SchemaVersion { get; set; }
        public string ScopeHash { get; set; } = string.Empty;

        public EventContract ToEventContract() => new(SchemaVersion, EventId, RecordType,
            new DateTimeOffset(OccurredAtUtcTicks, TimeSpan.Zero), Id, ScopeHash, Fields);
    }
}
