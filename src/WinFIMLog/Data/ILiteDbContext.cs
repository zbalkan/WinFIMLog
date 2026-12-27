using System;
using LiteDB;
using WinFIMLog.Events;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Data
{
    public interface ILiteDbContext : IDisposable
    {
        ILiteCollection<BaselineMember> BaselineMembers { get; }
        ILiteCollection<BaselineMetadata> Baselines { get; }
        ILiteCollection<EventOutboxRecord> EventOutbox { get; }
        ILiteCollection<JournalPosition> JournalPositions { get; }
        ILiteCollection<LatestState> FileStates { get; }

        ILiteCollection<ReconciliationResult> ReconciliationResults { get; }
        ILiteCollection<LatestState> RegistryStates { get; }

        bool ExecuteTransaction(Action action);
    }
}
