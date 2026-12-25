using System;
using System.Threading;
using LiteDB;

namespace WinFIMLog.FIM
{
    public class Change : IChange
    {
        private static long created;

        private string entity = string.Empty;

        /// <summary>ACL evidence, or null when it could not be read, for example after a key was deleted.</summary>
        public string? ACLs { get; set; }

        /// <summary>ACL evidence from the previously projected state, when available.</summary>
        public string PreviousACL { get; set; } = string.Empty;

        /// <summary>Consumer-facing confidence in the optional attribution.</summary>
        public string AttributionConfidence { get; set; } = "None";

        /// <summary>Technique used to obtain the optional identity evidence.</summary>
        public string AttributionMethod { get; set; } = "None";

        /// <summary>Machine-readable explanation when attribution is incomplete.</summary>
        public string? AttributionMissingReason { get; set; }

        /// <summary>Timestamp of the source event used for correlation.</summary>
        public DateTimeOffset? AttributionSourceTimestamp { get; set; }

        public AttributionStatus AttributionStatus { get; set; } = AttributionStatus.Unattributed;
        public ChangeCategory ChangeCategory { get; set; }

        public ConfigChangeType ConfigChangeType { get; set; }

        /// <summary>Position among the changes of this run. Unlike the time, it is never set back.</summary>
        [BsonIgnore]
        public long Order { get; } = Interlocked.Increment(ref created);

        /// <summary>When the change happened, in UTC.</summary>
        public DateTimeOffset DateTime { get; set; }

        /// <summary>How that time is known.</summary>
        public string DateTimeSource { get; set; } = EventTime.Notification;

        public string Entity
        {
            get => entity;
            set
            {
                entity = value;
                NormalizedEntity = value.ToUpperInvariant();
            }
        }

        /// <summary>Case-insensitive database key used by the latest-state projection.</summary>
        /// <remarks>
        /// LiteDB indexes compare persisted values rather than accepting a <see cref="StringComparer"/>.
        /// The invariant-normalized identity allows a unique index and avoids full collection scans.
        /// </remarks>
        public string NormalizedEntity { get; set; } = string.Empty;

        public string Id { get; set; } = string.Empty;

        /// <summary>Full path of the process executable, or null when Windows does not disclose it.</summary>
        public string? Image { get; set; }

        public int? ProcessID { get; set; }

        public string? ProcessName { get; set; }

        /// <summary>Canonical identity of the effective monitoring scope.</summary>
        public string ScopeHash { get; set; } = string.Empty;

        public string SourceComputer { get; set; } = string.Empty;
        public string? Username { get; set; }

        public string? UserSID { get; set; }
    }
}
