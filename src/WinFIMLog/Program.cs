using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WinFIMLog.Attribution;
using WinFIMLog.Configuration;
using WinFIMLog.Data;
using WinFIMLog.Events;
using WinFIMLog.FIM;
using WinFIMLog.Health;
using WinFIMLog.IO;
using WinFIMLog.Integrity;
using WinFIMLog.Jobs;
using WinFIMLog.Snapshots;
using WinFIMLog.Utils;

namespace WinFIMLog
{
    public static class Program
    {
        public static void Main(string[] args)
        {
            if (ServiceInstaller.TryHandleCommand(args))
            {
                return;
            }

            using var host = CreateHostBuilder(args).Build();
            FailureRecovery.Watch(host.Services);
            try
            {
                host.Run();
            }
            catch (OperationCanceledException exception)
            {
                host.Services.GetRequiredService<ILoggerFactory>()
                    .CreateLogger(typeof(Program).FullName!)
                    .LogInformation(exception, "Host lifetime cancelled; shutdown completed normally.");
            }
        }

        private static IHostBuilder CreateHostBuilder(string[] args) =>
            Host.CreateDefaultBuilder(args)
                // Must precede ClearProviders, which removes the Application log logger that it adds.
                .UseWindowsService()
                .ConfigureLogging(logging =>
                {
                    logging.ClearProviders();
                    logging.SetMinimumLevel(LogLevel.Information);
                    _ = logging.Services.AddSingleton<ILoggerProvider, EventProviderLoggerProvider>();
                })
                .ConfigureAppConfiguration(configuration => _ = configuration.AddWindowsRegistry(Registry.RootName, Registry.Hive, false))
                .ConfigureServices(services =>
                {
                    // Suppress console messages like "Application started. Press Ctrl+C to shut down.", "Hosting environment: Development", etc.
                    _ = services.Configure<ConsoleLifetimeOptions>(options => options.SuppressStatusMessages = true);
                    _ = services.AddOptions<SaclAttributionOptions>()
                        .BindConfiguration("Attribution:Sacl");
                    _ = services.AddOptions<RetentionOptions>()
                        .BindConfiguration("Retention");
                    _ = services.AddSingleton<IAuditPolicyConformance, WindowsAuditPolicyConformance>();
                    _ = services.AddSingleton<Settings>();
                    _ = services.AddOptions<LiteDbOptions>()
                        .Configure<Settings>((options, settings) => options.DatabasePath = settings.DatabasePath);
                    _ = services.AddSingleton<ILiteDbContext, LiteDbContext>();
                    _ = services.AddSingleton<IBuffer<FileSystemChange>, ChangeBuffer<FileSystemChange>>();
                    _ = services.AddSingleton<IBuffer<RegistryChange>, ChangeBuffer<RegistryChange>>();
                    _ = services.AddSingleton<HealthMetrics>();
                    _ = services.AddSingleton<SnapshotHealthState>();
                    _ = services.AddSingleton<IHealthReporter, HealthReporter>();
                    _ = services.AddSingleton<IEventProviderChannel, WindowsEventProviderChannel>();
                    _ = services.AddSingleton<IEventRecordWriter>(provider => new EventProviderSink(
                        provider.GetRequiredService<IEventProviderChannel>(), TimeSpan.FromSeconds(10)));
                    _ = services.AddSingleton<EventOutboxRepository>();
                    _ = services.AddSingleton<DurableEventOutboxSink>();
                    _ = services.AddSingleton<ILocalEventSink>(provider => provider.GetRequiredService<DurableEventOutboxSink>());
                    // Registered first so the durable publisher stops after every producer.
                    _ = services.AddHostedService<EventOutboxPublisher>();
                    _ = services.AddHostedService<StorageMaintenanceService>();
                    _ = services.AddSingleton<FileSystemCaptureQueue>();
                    _ = services.AddSingleton<ITpmBaselineIntegrity, TpmBaselineIntegrity>();
                    _ = services.AddSingleton<BaselineRepository>();
                    // Reject invalid settings before any source or snapshot hosted service starts.
                    _ = services.AddHostedService<SettingsStartupValidator>();
                    // Optional and deliberately independent of snapshot/completeness services.
                    _ = services.AddHostedService<SecurityAuditAttributionService>();
                    _ = services.AddSingleton<SnapshotService>();
                    _ = services.AddSingleton<ISnapshotCoordinator>(provider => provider.GetRequiredService<SnapshotService>());
                    _ = services.AddHostedService(provider => provider.GetRequiredService<SnapshotService>());
                    _ = services.AddHostedService<BaselineFindingPublisher>();
                    _ = services.AddHostedService<SnapshotHealthMonitor>();
                    _ = services.AddHostedService<ClockMonitor>();
                    // Hosted services are stopped in reverse registration order. Start the
                    // consumer first so monitors are stopped before the consumer drains buffers.
                    _ = services.AddHostedService<BufferConsumer>();
                    _ = services.AddHostedService<FileSystemEnrichmentWorker>();
                    _ = services.AddSingleton<ChangeJournalReplay>();
                    _ = services.AddHostedService<JobOrchestrator>();
                    // Stops before the monitors, so that nothing is missing between its last position and theirs.
                    _ = services.AddHostedService(provider => provider.GetRequiredService<ChangeJournalReplay>());
                });
    }
}
