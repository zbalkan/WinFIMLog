using System;
using System.Linq;
using System.ServiceProcess;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace WinFIMLog
{
    /// <summary>Makes Windows start the service again after an unexpected failure.</summary>
    /// <remarks>
    /// When a background service fails, the host stops in the normal way. That stores the waiting changes,
    /// but Windows sees a wanted stop unless the service reports an error code with it.
    /// </remarks>
    internal static class FailureRecovery
    {
        internal static void Watch(IServiceProvider services) => Watch(services, () =>
        {
            Environment.ExitCode = 1;
            if (services.GetRequiredService<IHostLifetime>() is ServiceBase service)
            {
                // ERROR_EXCEPTION_IN_SERVICE
                service.ExitCode = 1064;
            }
        });

        internal static void Watch(IServiceProvider services, Action onFailure)
        {
            // Resolved now, because the services can already be disposed when the host stops.
            var jobs = services.GetServices<IHostedService>().OfType<BackgroundService>().ToArray();
            services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() =>
            {
                // The host cancels the services only after this. One that is already cancelled has failed.
                if (jobs.Any(job => job.ExecuteTask is { IsFaulted: true } or { IsCanceled: true }))
                {
                    onFailure();
                }
            });
        }
    }
}
