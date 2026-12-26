using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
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
        private const int BUCKET_SIZE = 500;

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
        internal bool ProcessChanges() => ProcessFileSystemChanges() || ProcessRegistryChanges();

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
                        // ProcessChanges has already returned the batch to its buffer. Keep the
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

        private bool ProcessFileSystemChanges()
        {
            // read from stores as bulk and write to database.
            var fsCount = Math.Min(_fsStore.Count(), BUCKET_SIZE);
            if (fsCount > 0)
            {
                var fsChanges = _fsStore.Take(fsCount);

                try
                {
                    var records = new List<(EventContract Record, bool Error)>(fsChanges.Count);
                    var states = new LatestStates<FileSystemChange>(_ctx.FileSystemChanges);
                    foreach (var change in fsChanges)
                    {
                        // A change from the journal can be older than the stored state.
                        if (_settings.EnableLocalDatabase && !(change.DateTimeSource == EventTime.Journal &&
                            states.Find(change.Entity)?.DateTime > change.DateTime))
                        {
                            // The state before a rename is stored under the old name.
                            change.SetPrevious(states.Find(change.OldPath ?? change.Entity));
                            if (change.OldPath is not null)
                            {
                                states.Remove(change.OldPath);
                            }

                            states.Update(change);
                        }

                        records.Add((FindingEventFactory.FileSystem(change), false));
                    }
                    Retry(() => _outbox.EnqueueBatch(records, () =>
                    {
                        if (_settings.EnableLocalDatabase)
                        {
                            states.Save();
                        }
                    }), "LiteDBOutbox");
                    Debug.WriteLine($"Successfully persisted and enqueued {fsCount} items.");
                }
                catch
                {
                    // Taking a batch is not an acknowledgement: return it on terminal sink
                    // failure so later iterations can retry rather than silently losing it.
                    _fsStore.Return(fsChanges);
                    throw;
                }

                return true;
            }

            return false;
        }

        private bool ProcessRegistryChanges()
        {
            var regCount = Math.Min(_regStore.Count(), BUCKET_SIZE);
            if (regCount > 0)
            {
                var regChanges = _regStore.Take(regCount);
                try
                {
                    var records = new List<(EventContract Record, bool Error)>(regChanges.Count);
                    var states = new LatestStates<RegistryChange>(_ctx.RegistryChanges);
                    foreach (var change in regChanges)
                    {
                        if (_settings.EnableLocalDatabase)
                        {
                            change.PreviousACL = states.Find(change.Entity)?.ACLs ?? string.Empty;
                            states.Update(change);
                        }
                        records.Add((FindingEventFactory.Registry(change), false));
                    }
                    Retry(() => _outbox.EnqueueBatch(records, () =>
                    {
                        if (_settings.EnableLocalDatabase)
                        {
                            states.Save();
                        }
                    }), "LiteDBOutbox");
                    Debug.WriteLine($"Successfully persisted and enqueued {regCount} items.");
                }
                catch
                {
                    _regStore.Return(regChanges);
                    throw;
                }

                return true;
            }

            return false;
        }

        private void Retry(Func<int> write, string sink)
        {
            Exception? last = null;
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try { _ = write(); return; }
                catch (Exception exception)
                {
                    last = exception;
                    _health.SinkFailure(sink, exception.GetType().Name, attempt);
                    if (attempt < 3)
                    {
                        Thread.Sleep(TimeSpan.FromMilliseconds(100 * (1 << (attempt - 1))));
                    }
                }
            }
            throw new InvalidOperationException($"{sink} write failed after retries; batch was not acknowledged.", last);
        }

        private void Retry(Action write, string sink) => Retry(() => { write(); return 1; }, sink);
    }
}
