using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LiteDB;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WinFIMLog.Data;
using WinFIMLog.Events;
using WinFIMLog.FIM;
using WinFIMLog.Health;

namespace WinFIMLog
{
    internal partial class BufferConsumer : BackgroundService
    {
        private const int BatchSize = 500;

        private readonly ILiteDbContext _ctx;

        private readonly IBuffer<FileSystemChange> _fsStore;

        private readonly IHealthReporter _health;
        private readonly ILogger<JobOrchestrator> _logger;

        private readonly EventOutboxRepository _outbox;
        private readonly IBuffer<RegistryChange> _regStore;

        private readonly Settings _settings;

        public BufferConsumer(ILogger<JobOrchestrator> logger,
                      IBuffer<FileSystemChange> fsStore,
                      IBuffer<RegistryChange> regStore,
                      ILiteDbContext ctx,
                      Settings settings,
                      IHealthReporter health,
                      EventOutboxRepository outbox)
        {
            _logger = logger;
            _fsStore = fsStore;
            _regStore = regStore;
            _ctx = ctx;
            _settings = settings;
            _health = health;
            _outbox = outbox;
        }

        // Cannot run in parallel as the local database does not support concurrent writes.
        internal bool ProcessChanges() => Process(_fsStore, Store) || Process(_regStore, Store);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("Initiated Service");
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        if (!ProcessChanges())
                        {
                            await Task.Delay(TimeSpan.FromMilliseconds(100), stoppingToken);
                        }
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        _logger.LogInformation("Service halt requested; ending processing loop.");
                        break;
                    }
                    catch (Exception exception)
                    {
                        // ProcessChanges has already returned the changes to their buffer. Keep the
                        // hosted worker alive so a transient disk/database outage can recover.
                        _health.SinkFailure("Service", exception.GetType().Name, 4);
                        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Normal service shutdown.
            }
            finally
            {
                // The orchestrator is stopped first, so no new monitor events can arrive while
                // the remaining changes are persisted and logged.
                try
                {
                    while (ProcessChanges()) { }
                }
                catch (Exception exception)
                {
                    _health.CoverageGap("Service", _settings.ScopeHash,
                        $"ShutdownDrainFailed:{exception.GetType().Name}");
                }

                _logger.LogInformation("Service stopped after draining its buffers");
            }
        }

        private bool Process<T>(IBuffer<T> buffer, Func<List<T>, List<(EventContract Record, bool Error)>> store)
            where T : Change
        {
            var changes = buffer.Take(BatchSize);
            if (changes.Count == 0)
            {
                return false;
            }

            if (!TryStore(changes, store))
            {
                StoreOneByOne(changes, store, buffer);
            }

            return true;
        }

        /// <summary>Stores a batch that failed as a whole, so that one change cannot hold back the others.</summary>
        private void StoreOneByOne<T>(List<T> changes, Func<List<T>, List<(EventContract Record, bool Error)>> store, IBuffer<T> buffer)
            where T : Change
        {
            for (var index = 0; index < changes.Count; index++)
            {
                try
                {
                    try
                    {
                        _outbox.EnqueueBatch(() => store([changes[index]]));
                    }
                    catch (Exception exception) when (!IsDatabaseFailure(exception))
                    {
                        // If the database takes this report, it works and refuses only the change.
                        _outbox.Enqueue(EventContract.Create(EventIdCatalog.CoverageGap, "CoverageGap", Guid.NewGuid().ToString("N"),
                            changes[index].ScopeHash, new Dictionary<string, object?>
                            {
                                ["Source"] = "Database",
                                ["Scope"] = changes[index].Entity,
                                ["Reason"] = $"ChangeRefused:{exception.GetType().Name}",
                                ["LostCount"] = 1L
                            }), error: true);
                    }
                }
                catch
                {
                    // The database is out of order. The changes wait in their order for the next attempt.
                    buffer.Return(changes[index..]);
                    throw;
                }
            }
        }

        // InvalidOperationException means that a transaction did not commit.
        private static bool IsDatabaseFailure(Exception exception) =>
            exception is IOException or UnauthorizedAccessException or InvalidOperationException or
                LiteException { ErrorCode: LiteException.LOCK_TIMEOUT };

        // Stores the latest states and returns the events. A failed transaction repeats all of it.
        private List<(EventContract Record, bool Error)> Store(List<FileSystemChange> changes)
        {
            if (_settings.EnableLocalDatabase)
            {
                var states = new LatestStates(_ctx.FileStates);
                foreach (var change in changes)
                {
                    // A change from the journal can be older than the stored state.
                    if (change.DateTimeSource == EventTime.Journal && states.Find(change.Entity)?.Time > change.DateTime)
                    {
                        continue;
                    }

                    // The state before a rename is stored under the old name.
                    change.SetPrevious(states.Find(change.OldPath ?? change.Entity));
                    if (change.OldPath is not null)
                    {
                        states.Remove(change.OldPath);
                    }

                    states.Update(LatestState.Of(change));
                }

                states.Save();
            }

            return changes.ConvertAll(change => (FindingEventFactory.FileSystem(change), false));
        }

        private List<(EventContract Record, bool Error)> Store(List<RegistryChange> changes)
        {
            if (_settings.EnableLocalDatabase)
            {
                var states = new LatestStates(_ctx.RegistryStates);
                foreach (var change in changes)
                {
                    change.PreviousACL = states.Find(change.Entity)?.Acl ?? string.Empty;
                    states.Update(LatestState.Of(change));
                }

                states.Save();
            }

            return changes.ConvertAll(change => (FindingEventFactory.Registry(change), false));
        }

        private bool TryStore<T>(List<T> changes, Func<List<T>, List<(EventContract Record, bool Error)>> store)
        {
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    _outbox.EnqueueBatch(() => store(changes));
                    return true;
                }
                catch (Exception exception)
                {
                    _health.SinkFailure("LiteDBOutbox", exception.GetType().Name, attempt);
                    if (attempt < 3)
                    {
                        Thread.Sleep(TimeSpan.FromMilliseconds(100 * (1 << (attempt - 1))));
                    }
                }
            }

            return false;
        }
    }
}
