using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Microsoft.Extensions.Logging;
using WinFIMLog.Events;
using WinFIMLog.IO;

namespace WinFIMLog.Utils
{
    /// <summary>Writes service messages through the event provider, next to the findings.</summary>
    /// <remarks>
    /// Messages do not pass the outbox, because the outbox itself logs its failures. When the
    /// provider cannot record, warnings and errors go to the Application log instead.
    /// </remarks>
    internal sealed class EventProviderLoggerProvider(
        IEventRecordWriter writer, Action<string, EventLogEntryType> writeFallback) : ILoggerProvider
    {
        private const string FallbackSource = ".NET Runtime";
        private const int FallbackEventId = 1000;

        // A disabled channel fails every pending record, which would otherwise flood the Application log.
        private static readonly TimeSpan FallbackInterval = TimeSpan.FromMinutes(1);

        private long lastFallback;

        public EventProviderLoggerProvider(IEventRecordWriter writer) : this(writer,
            (message, type) => EventLog.WriteEntry(FallbackSource, message, type, FallbackEventId))
        { }

        public ILogger CreateLogger(string categoryName) => new EventProviderLogger(this, categoryName);

        public void Dispose()
        { }

        private void Write(EventContract record)
        {
            try
            {
                writer.Write(record);
            }
            catch (Exception exception)
            {
                WriteFallback(record, exception);
            }
        }

        // Logging must never throw: an exception here ends the background service that logged.
        private void WriteFallback(EventContract record, Exception reason)
        {
            var type = EventIdCatalog.EntryType(record.EventId);
            var previous = Interlocked.Read(ref lastFallback);
            var now = Stopwatch.GetTimestamp();
            if (type == EventLogEntryType.Information ||
                (previous != 0 && Stopwatch.GetElapsedTime(previous, now) < FallbackInterval) ||
                Interlocked.CompareExchange(ref lastFallback, now, previous) != previous)
            {
                return;
            }

            try
            {
                writeFallback($"WinFIMLog could not write to its Event Log channel: " +
                    $"{EventFieldFormatter.FormatValue(reason.Message)}{Environment.NewLine}" +
                    $"{EventFieldFormatter.FormatValue(record.Fields["Message"])}{Environment.NewLine}" +
                    $"{EventFieldFormatter.FormatValue(record.Fields["Exception"])}", type);
            }
            catch (Exception)
            { /* No log is left to report to. */ }
        }

        private sealed class EventProviderLogger(EventProviderLoggerProvider provider, string component) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel is >= LogLevel.Information and not LogLevel.None;

            // Event IDs of other libraries are not part of the event contract, so only the level counts.
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
                Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel))
                {
                    return;
                }

                // Cancellation is part of a normal shutdown.
                var isCancellation = exception is OperationCanceledException;
                var id = logLevel switch
                {
                    _ when isCancellation => EventIdCatalog.ServiceInformation,
                    LogLevel.Error or LogLevel.Critical => EventIdCatalog.ServiceError,
                    LogLevel.Warning => EventIdCatalog.ServiceWarning,
                    _ => EventIdCatalog.ServiceInformation
                };
                provider.Write(EventContract.Create(id, "ServiceMessage", Guid.NewGuid().ToString("N"), string.Empty,
                    new Dictionary<string, object?>
                    {
                        ["Component"] = component,
                        ["Message"] = formatter(state, exception),
                        ["Exception"] = isCancellation ? exception!.Message : exception?.ToString()
                    }));
            }
        }
    }
}
