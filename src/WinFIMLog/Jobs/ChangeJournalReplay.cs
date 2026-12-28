using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NUlid;
using WinFIMLog.Data;
using WinFIMLog.FIM;
using WinFIMLog.Health;
using static WinFIMLog.IO.FileSystem;

namespace WinFIMLog.Jobs
{
    /// <summary>Reports files that appeared and vanished while live monitoring missed changes.</summary>
    /// <remarks>
    /// It notes the end of the NTFS change journal regularly. After a gap, it reads the journal from
    /// the last position at which nothing was missing. Notifications can be lost shortly before the
    /// loss is known, so that is always the position before the latest one. Changes that were
    /// reported live around the gap can therefore be repeated.
    /// </remarks>
    public sealed class ChangeJournalReplay : BackgroundService
    {
        private const string Source = "ChangeJournal";

        // Limits the memory. A journal of the usual size has fewer entries.
        private const int MaximumEntries = 1_000_000;

        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
        private readonly HealthMetrics _capture;
        private readonly ILiteDbContext _context;
        private readonly IHealthReporter _health;
        private readonly ILogger<ChangeJournalReplay> _logger;
        private readonly IBuffer<FileSystemChange> _output;
        private readonly Dictionary<string, State> _states = new(StringComparer.OrdinalIgnoreCase);
        private readonly Settings _settings;
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly HashSet<string> _withoutJournal = new(StringComparer.OrdinalIgnoreCase);
        private int _requested;

        public ChangeJournalReplay(Settings settings, ILiteDbContext context, IBuffer<FileSystemChange> output,
            HealthMetrics capture, IHealthReporter health, ILogger<ChangeJournalReplay> logger)
        {
            _settings = settings;
            _context = context;
            _output = output;
            _capture = capture;
            _health = health;
            _logger = logger;
        }

        /// <summary>Asks for a replay because changes were missed. The first call also starts the work.</summary>
        public void Request()
        {
            Volatile.Write(ref _requested, 1);
            _started.TrySetResult();
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await _started.Task.WaitAsync(stoppingToken);
                while (true)
                {
                    await UpdateAsync();
                    await Task.Delay(Interval, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Watching goes on until the monitors stop after this service.
                if (_started.Task.IsCompleted)
                {
                    await UpdateAsync(stopping: true);
                }
            }
        }

        internal async Task UpdateAsync(bool stopping = false)
        {
            var missed = Interlocked.Exchange(ref _requested, 0) != 0;
            foreach (var drive in Drives())
            {
                try
                {
                    await UpdateAsync(drive, missed, stopping);
                }
                catch (Exception exception)
                {
                    _states.Remove(drive);
                    _logger.LogWarning(exception, "Could not read the NTFS change journal of {Drive}", drive);
                    if (missed)
                    {
                        _health.CoverageGap(Source, drive, $"ReadFailed:{exception.GetType().Name}");
                    }
                }
            }
        }

        private async Task UpdateAsync(string drive, bool missed, bool stopping)
        {
            if (new DriveInfo(drive) is not { IsReady: true, DriveFormat: "NTFS" })
            {
                return;
            }

            using var journal = ChangeJournal.Open(drive);
            if (journal.Query() is not { } range)
            {
                _states.Remove(drive);
                if (_withoutJournal.Add(drive))
                {
                    _logger.LogWarning("{Drive} has no NTFS change journal. Files that are created and deleted while monitoring misses changes are not found there.", drive);
                }

                return;
            }

            _withoutJournal.Remove(drive);
            var state = _states.GetValueOrDefault(drive) ?? Load(drive) ?? new State(range.JournalId, range.Next, range.Next);

            // After a crash, the journal is the only trace of a change that was not stored.
            if (EverythingIsStored())
            {
                Save(drive, state);
            }

            var end = range.Next;
            if (missed)
            {
                end = await ReplayAsync(drive, journal, range, state) ?? end;
            }

            // After a replay nothing is missing up to its end. A new journal has other positions.
            var complete = missed || stopping || state.JournalId != range.JournalId;
            state = new State(range.JournalId, complete ? end : Math.Min(state.Latest, end), end);
            _states[drive] = state;
            if (stopping && !missed && EverythingIsStored())
            {
                Save(drive, state);
            }
        }

        // A notification leaves the capture queue only after its change is in the buffer, so the order matters.
        private bool EverythingIsStored() => _capture.QueueDepth == 0 && _output.Count() == 0;

        private async Task<long?> ReplayAsync(string drive, ChangeJournal journal, JournalRange range, State state)
        {
            if (state.JournalId != range.JournalId)
            {
                _health.CoverageGap(Source, drive, "JournalRecreated");
                return null;
            }

            var from = state.Safe;
            if (from < range.First)
            {
                _health.CoverageGap(Source, drive, "JournalOverwritten");
                from = range.First;
            }

            var started = Stopwatch.GetTimestamp();
            var configuration = _settings.Capture();
            List<VanishedName> names;
            int entries;
            int unknown;
            long end;
            var attempt = 0;
            do
            {
                // A folder can be deleted after the journal was read. The next attempt knows its name.
                entries = 0;
                end = from;
                names = VanishedNames.Find(
                    journal.Read(range.JournalId, from, position => end = position).TakeWhile(_ => entries++ < MaximumEntries),
                    drive, journal.Find, out unknown);
            }
            while (unknown > 0 && ++attempt < 2);

            if (entries > MaximumEntries)
            {
                _health.CoverageGap(Source, drive, "TooManyChanges");
                end = range.Next;
            }

            if (unknown > 0)
            {
                _health.CoverageGap(Source, drive, "UnknownFolder", unknown);
            }

            var reported = 0;
            foreach (var name in names.Where(name => configuration.IsMonitoredPath(name.Path)))
            {
                if (name.Appeared is { } appeared)
                {
                    await _output.Add(Change(name, ChangeCategory.Created, appeared, configuration.ScopeHash));
                }

                await _output.Add(Change(name, ChangeCategory.Deleted, name.Vanished, configuration.ScopeHash));
                reported++;
            }

            _logger.LogInformation(
                "Read {Entries} entries of the NTFS change journal of {Drive} in {Seconds:F1} seconds. {Count} monitored names vanished while changes were missed.",
                entries, drive, Stopwatch.GetElapsedTime(started).TotalSeconds, reported);
            return end;
        }

        private static FileSystemChange Change(VanishedName name, ChangeCategory category, DateTimeOffset time, string scopeHash) => new()
        {
            Id = Ulid.NewUlid().ToString(),
            ChangeCategory = category,
            ConfigChangeType = ConfigChangeType.FileSystem,
            Entity = name.Path,
            FullPath = name.Path,
            DateTime = time,
            DateTimeSource = EventTime.Journal,
            ObjectType = name.IsFolder ? ObjectType.Directory : ObjectType.File,
            SourceComputer = Environment.MachineName,
            ScopeHash = scopeHash,
            AttributionMissingReason = "ReadFromChangeJournal"
        };

        private IEnumerable<string> Drives() => _settings.Capture().MonitoredPaths
            .Select(path => Path.GetPathRoot(path) ?? string.Empty)
            .Where(root => root.Length == 3 && root[1] == ':')
            .Select(root => root[..2].ToUpperInvariant())
            .Distinct();

        private State? Load(string drive) => _context.JournalPositions.FindById(drive) is { } stored
            ? new State(unchecked((ulong)stored.JournalId), stored.Position, stored.Position) : null;

        private void Save(string drive, State state) => _context.ExecuteTransaction(() =>
            _context.JournalPositions.Upsert(new JournalPosition
            {
                Id = drive,
                JournalId = unchecked((long)state.JournalId),
                Position = state.Safe
            }));

        /// <param name="Safe">Nothing was missed up to this position.</param>
        /// <param name="Latest">The end of the journal at the last look.</param>
        private sealed record State(ulong JournalId, long Safe, long Latest);
    }
}
