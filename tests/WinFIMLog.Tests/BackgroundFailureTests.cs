using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Data;
using WinFIMLog.Events;
using WinFIMLog.Health;
using WinFIMLog.IO;
using WinFIMLog.Integrity;
using WinFIMLog.Jobs;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Tests;

/// <summary>An exception that leaves a background service ends the whole process, and with it all monitoring.</summary>
[TestClass]
public sealed class BackgroundFailureTests
{
    private readonly CountingLogger log = new();

    [TestMethod]
    public Task Baseline_findings_are_published_again_after_a_database_failure() => KeepsRunning(new BaselineFindingPublisher(
        new BaselineRepository(BrokenDatabase()), new NoSink(), log.For<BaselineFindingPublisher>()));

    [TestMethod]
    public Task Storage_maintenance_survives_a_database_failure() => KeepsRunning(new StorageMaintenanceService(
        new EventOutboxRepository(BrokenDatabase()), Options.Create(new RetentionOptions()), log.For<StorageMaintenanceService>()));

    [TestMethod]
    public async Task Snapshots_are_tried_again_after_a_database_failure()
    {
        var state = new SnapshotHealthState();
        await KeepsRunning(new SnapshotService(new BaselineRepository(BrokenDatabase()),
            new Settings(SettingsAtomicPublicationTests.GenerationForTest("scope", Path.GetTempPath())), log.For<SnapshotService>(),
            new NoHealth(), state, Options.Create(new RetentionOptions()), new NoTpm()));

        Assert.AreNotEqual(0, state.FileSystemFailures);
    }

    [TestMethod]
    [DataRow(typeof(IOException))]
    [DataRow(typeof(OperationCanceledException), DisplayName = "cancelled without a stop")]
    [DataRow(null)]
    public async Task Only_a_failed_background_service_makes_the_stop_a_failure(Type? failure)
    {
        var failures = 0;
        using var host = new HostBuilder().ConfigureServices(services => services.AddHostedService(_ => new Job(failure))).Build();
        FailureRecovery.Watch(host.Services, () => failures++);

        await host.StartAsync();
        if (failure is null)
        {
            host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
        }

        await host.WaitForShutdownAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.AreEqual(failure is null ? 0 : 1, failures);
    }

    [TestMethod]
    public void A_service_that_cannot_be_created_fails_in_the_host_which_reports_it()
    {
        using var host = new HostBuilder().ConfigureServices(services => services.AddHostedService<Job>(
            _ => throw new InvalidOperationException("invalid settings"))).Build();

        FailureRecovery.Watch(host.Services, () => { });

        Assert.Throws<InvalidOperationException>(() => host.Start());
    }

    private static ILiteDbContext BrokenDatabase() => DispatchProxy.Create<ILiteDbContext, Broken>();

    private async Task KeepsRunning(BackgroundService service)
    {
        using (service)
        {
            await service.StartAsync(CancellationToken.None);
            var waited = Stopwatch.StartNew();
            while (log.Errors == 0 && !service.ExecuteTask!.IsCompleted && waited.Elapsed < TimeSpan.FromSeconds(20))
            {
                await Task.Delay(20);
            }

            Assert.AreNotEqual(0, log.Errors, "The failure was not reported.");
            await Task.Delay(100);
            Assert.IsFalse(service.ExecuteTask!.IsCompleted, "The service has ended.");
            await service.StopAsync(CancellationToken.None);
        }
    }

    public class Broken : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => throw new IOException("The disk is broken.");
    }

    private sealed class Job(Type? failure) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Yield();
            if (failure is not null)
            {
                throw (Exception)Activator.CreateInstance(failure)!;
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
        }
    }

    private sealed class NoHealth : IHealthReporter
    {
        public void CoverageGap(string source, string scope, string reason, long lostCount = 1)
        { }

        public void SinkFailure(string sink, string reason, int attempt)
        { }

        public void SourceRecovered(string source, string scope, string action)
        { }
    }

    private sealed class NoTpm : ITpmBaselineIntegrity
    {
        public bool TryPrepare(out string reason) { reason = string.Empty; return false; }

        public bool TrySeal(BaselineMetadata baseline, IReadOnlyCollection<BaselineMember> members, out string reason)
        { reason = string.Empty; return false; }

        public bool TryVerify(BaselineMetadata baseline, IReadOnlyCollection<BaselineMember> members, out string reason)
        { reason = string.Empty; return false; }
    }

    private sealed class NoSink : ILocalEventSink
    {
        public void Write(EventContract record, bool error = false)
        { }
    }

    private sealed class CountingLogger
    {
        private int errors;

        internal int Errors => Volatile.Read(ref errors);

        internal ILogger<T> For<T>() => new Logger<T>(this);

        private sealed class Logger<T>(CountingLogger owner) : ILogger<T>
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (logLevel >= LogLevel.Error)
                {
                    Interlocked.Increment(ref owner.errors);
                }
            }
        }
    }
}
