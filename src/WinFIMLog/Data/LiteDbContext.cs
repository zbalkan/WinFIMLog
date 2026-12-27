using System;
using System.Threading;
using LiteDB;
using Microsoft.Extensions.Options;
using WinFIMLog.Events;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Data
{
    public partial class LiteDbContext : ILiteDbContext
    {
        /// <summary>
        ///     The default size is 80MB
        /// </summary>
        private const long InitialDatabaseSize = 80 * MB;

        private const long MB = 1024 * 1024;
        private readonly LiteDatabase _database;
        private readonly Lock writeLock = new();
        private bool disposedValue;

        /// <summary>
        ///     Hardcoded database file name is fim.db. Initial database size is set to 800MB for
        ///     performance reasons.
        /// </summary>
        public LiteDbContext(IOptions<LiteDbOptions> options)
        {
            _database = new LiteDatabase(new ConnectionString()
            {
                Filename = options.Value.DatabasePath,
                Connection = ConnectionType.Shared,
                InitialSize = InitialDatabaseSize
            },
                Mapper());

            FileStates = _database.GetCollection<LatestState>("fileStates");
            RegistryStates = _database.GetCollection<LatestState>("registryStates");

            Baselines = _database.GetCollection<BaselineMetadata>("baselines");
            Baselines.EnsureIndex(x => x.Status);
            Baselines.EnsureIndex(x => x.Source);
            BaselineMembers = _database.GetCollection<BaselineMember>("baselineMembers");
            BaselineMembers.EnsureIndex(x => x.BaselineId);
            ReconciliationResults = _database.GetCollection<ReconciliationResult>("reconciliationResults");
            ReconciliationResults.EnsureIndex(x => x.BaselineId);
            ReconciliationResults.EnsureIndex(x => x.DeliveredAt);
            EventOutbox = _database.GetCollection<EventOutboxRecord>("eventOutbox");
            EventOutbox.EnsureIndex(x => x.DeliveredAt);
            EventOutbox.EnsureIndex(x => x.CreatedAt);
            EventOutbox.EnsureIndex(x => x.NextAttemptAt);
            JournalPositions = _database.GetCollection<JournalPosition>("journalPositions");
        }

        public ILiteCollection<BaselineMember> BaselineMembers { get; }
        public ILiteCollection<BaselineMetadata> Baselines { get; }
        public ILiteCollection<EventOutboxRecord> EventOutbox { get; }
        public ILiteCollection<JournalPosition> JournalPositions { get; }
        public ILiteCollection<LatestState> FileStates { get; }

        public ILiteCollection<ReconciliationResult> ReconciliationResults { get; }
        public ILiteCollection<LatestState> RegistryStates { get; }

        /// <summary>Stores evidence as it is.</summary>
        /// <remarks>
        /// By default LiteDB removes outer spaces, so a name is not found again. It also refuses text with
        /// half of a surrogate pair, which Windows allows in names. Such text is stored as bytes.
        /// </remarks>
        private static BsonMapper Mapper()
        {
            var mapper = new BsonMapper { TrimWhitespace = false };
            mapper.RegisterType(
                text => text.Length == 0 ? BsonValue.Null
                    : Utf16.IsValid(text) ? new BsonValue(text) : new BsonValue(Utf16.GetBytes(text)),
                value => value.IsBinary ? Utf16.GetString(value.AsBinary) : value.AsString);
            return mapper;
        }

        #region Dispose

        public void Dispose()
        {
            // Do not change this code. Put cleanup code in 'Dispose(bool disposing)' method
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }

        public bool ExecuteTransaction(Action action)
        {
            lock (writeLock)
            {
                return _database.BeginTrans() && Execute(action);
            }
        }

        private void Dispose(bool disposing)
        {
            if (!disposedValue)
            {
                if (disposing)
                {
                    _database.Dispose();
                }

                disposedValue = true;
            }
        }

        private bool Execute(Action action)
        {
            try
            {
                action();
                return _database.Commit();
            }
            catch
            {
                _database.Rollback();
                throw;
            }
        }

        #endregion Dispose
    }
}
