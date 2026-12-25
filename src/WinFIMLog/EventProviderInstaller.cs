using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace WinFIMLog
{
    /// <summary>Registers and removes the provider that writes the events with named fields.</summary>
    internal static class EventProviderInstaller
    {
        private const string Provider = "DeltaZulu-WinFIMLog-Monitor";
        private const string Channel = Provider + "/Operational";
        private const string Manifest = "WinFIMLog.man";
        private const string Resources = "WinFIMLog.EventProvider.dll";

        // ERROR_WMI_INSTANCE_NOT_FOUND. Windows returns it while it still closes the previous channel.
        private const int ChannelNotReady = 4201;
        private const int RegistrationAttempts = 15;
        private const long MaximumLogBytes = 128 * 1024 * 1024;

        /// <summary>Registers the provider of an installed service. An upgrade replaces the old definition.</summary>
        internal static void Register(string directory)
        {
            // The channel grants write access to the service SID, which the service has only after this call.
            Run("sc.exe", "sidtype", ServiceInstaller.ServiceName, "unrestricted");
            var resources = Path.Combine(directory, Resources);
            string[] import = ["im", Path.Combine(directory, Manifest), "/rf:" + resources, "/mf:" + resources];
            for (var attempt = 1; ; attempt++)
            {
                // A failed attempt can leave a part of the registration behind.
                Unregister(directory);
                var result = ServiceInstaller.RunProcess("wevtutil.exe", import);
                if (result.ExitCode == 0)
                {
                    break;
                }

                if (result.ExitCode != ChannelNotReady || attempt == RegistrationAttempts)
                {
                    throw Failure("wevtutil.exe", import, result);
                }

                Thread.Sleep(TimeSpan.FromSeconds(2));
            }

            Run("wevtutil.exe", "sl", Channel, "/ms:" + MaximumLogBytes);
        }

        /// <summary>Removes the provider and, only if asked, the recorded events.</summary>
        /// <returns>The path of the event log file if it remains, otherwise null.</returns>
        internal static string? Remove(string directory, bool removeEvents)
        {
            Unregister(directory);

            // .NET registers this source in the Application log when the service starts. In versions
            // before 0.2.0 it belonged to a log of the same name, which is left alone.
            if (EventLog.SourceExists(ServiceInstaller.ServiceName) &&
                EventLog.LogNameFromSourceName(ServiceInstaller.ServiceName, ".") == "Application")
            {
                EventLog.DeleteEventSource(ServiceInstaller.ServiceName);
            }

            // Unregistering keeps the file of the channel, and the Event Log service may still hold it.
            var file = Path.Combine(Environment.SystemDirectory, "winevt", "Logs", Channel.Replace("/", "%4") + ".evtx");
            for (var attempt = 1; removeEvents && attempt <= 20 && File.Exists(file); attempt++)
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(500);
                }
            }

            return File.Exists(file) ? file : null;
        }

        private static void Unregister(string directory)
        {
            var registered = Run("wevtutil.exe", "ep")
                .Split('\n', StringSplitOptions.TrimEntries)
                .Contains(Provider, StringComparer.OrdinalIgnoreCase);
            if (registered)
            {
                // An installation can be incomplete, and the running program always has its own manifest.
                var installed = Path.Combine(directory, Manifest);
                Run("wevtutil.exe", "um", File.Exists(installed) ? installed : Path.Combine(AppContext.BaseDirectory, Manifest));
            }
        }

        private static string Run(string tool, params string[] arguments)
        {
            var result = ServiceInstaller.RunProcess(tool, arguments);
            return result.ExitCode == 0 ? result.Output : throw Failure(tool, arguments, result);
        }

        private static InvalidOperationException Failure(string tool, string[] arguments, ServiceInstaller.ProcessResult result) =>
            new($"{tool} {string.Join(' ', arguments)} failed with exit code {result.ExitCode}.{Environment.NewLine}{result.Output}");
    }
}
