using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using WinFIMLog.Integrity;

namespace WinFIMLog
{
    internal static class ServiceInstaller
    {
        internal const string ServiceName = "WinFIMLog";
        private const string DefaultInstallFolderName = "WinFIMLog";
        private const string ClosePrograms = "Close Event Viewer and every terminal window that showed WinFIMLog events";
        private const string Description = "A File Integrity Monitoring service that keeps track of file changes in specified folders.";
        private const string DisplayName = "WinFIMLog";

        // Versions up to 0.2.2 registered the event provider with these scripts.
        private static readonly string[] ScriptsOfOlderVersions = ["install-event-channels.ps1", "uninstall-event-channels.ps1"];

        // Longer than the host's 30-second shutdown limit, which the event drain may use in full.
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(60);

        internal static bool TryHandleCommand(string[] args)
        {
            if (args.Length == 0)
            {
                return false;
            }

            var options = args.Skip(1).ToArray();
            switch (args[0].ToLowerInvariant())
            {
                case "install":
                case "-i":
                case "--install":
                    Run(Install, options, "installed");
                    return true;

                case "uninstall":
                case "-u":
                case "--uninstall":
                    Run(Uninstall, options, "removed");
                    return true;

                case "help":
                case "-h":
                case "--help":
                case "/?":
                    WriteUsage();
                    return true;

                default:
                    return false;
            }
        }

        /// <summary>Runs a command for a person or, with --quiet, for a script.</summary>
        private static void Run(Action<string[], TextWriter> command, string[] options, string result)
        {
            // An uninstall can rename the running program as its last step, and .NET cannot load the
            // console after that.
            var errors = Console.Error;
            var output = HasOption(options, "--quiet") ? TextWriter.Null : Console.Out;
            try
            {
                command(options, output);
            }
            catch (Exception exception)
            {
                errors.WriteLine($"{ServiceName} could not be {result}: {exception.Message}");
                Environment.ExitCode = 1;
            }
        }

        /// <returns>True if another program still uses a previous version of a file.</returns>
        private static bool CopyApplicationFiles(string sourceDirectory, string installDirectory, string sourceExecutable, string targetExecutable)
        {
            var previousInUse = false;
            foreach (var file in Directory.EnumerateFiles(sourceDirectory))
            {
                var target = Path.Combine(installDirectory, Path.GetFileName(file));
                if (string.Equals(file, target, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                previousInUse |= FilesInUse.Copy(file, target);
            }

            if (!File.Exists(targetExecutable))
            {
                File.Copy(sourceExecutable, targetExecutable, overwrite: true);
            }

            return previousInUse;
        }

        private static string GetCurrentExecutablePath() =>
            Environment.ProcessPath ?? throw new InvalidOperationException("Cannot determine the current executable path.");

        private static string GetDefaultInstallDirectory()
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            return Path.Combine(programFiles, DefaultInstallFolderName);
        }

        private static string? GetOption(string[] args, string optionName)
        {
            for (var i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], optionName, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    return args[i + 1];
                }
            }

            return null;
        }

        private static bool HasOption(string[] args, string optionName) =>
            args.Any(arg => string.Equals(arg, optionName, StringComparison.OrdinalIgnoreCase));

        private static void Install(string[] args, TextWriter output)
        {
            var installDirectory = Path.GetFullPath(GetOption(args, "--install-dir") ?? GetDefaultInstallDirectory());
            var startService = HasOption(args, "--start");
            var sourceExecutable = GetCurrentExecutablePath();
            var targetExecutable = Path.Combine(installDirectory, Path.GetFileName(sourceExecutable));

            var serviceExists = ServiceExists();
            if (serviceExists)
            {
                StopService();
            }

            Directory.CreateDirectory(installDirectory);
            FilesInUse.DeleteSetAside(installDirectory);
            var previousInUse = CopyApplicationFiles(Path.GetDirectoryName(sourceExecutable)!, installDirectory, sourceExecutable, targetExecutable);
            foreach (var script in ScriptsOfOlderVersions)
            {
                File.Delete(Path.Combine(installDirectory, script));
            }

            var quotedBinaryPath = Quote(targetExecutable);
            if (serviceExists)
            {
                RunSc("config", ServiceName, "binPath=", quotedBinaryPath, "start=", "auto", "DisplayName=", DisplayName);
            }
            else
            {
                RunSc("create", ServiceName, "binPath=", quotedBinaryPath, "start=", "auto", "DisplayName=", DisplayName);
            }

            RunSc("description", ServiceName, Description);
            RunSc("failure", ServiceName, "reset=", "86400", "actions=", "restart/60000/restart/60000/restart/60000");
            EventProviderInstaller.Register(installDirectory);

            if (startService)
            {
                RunSc("start", ServiceName);
            }

            output.WriteLine($"{ServiceName} installed to '{installDirectory}'.");
            if (previousInUse)
            {
                output.WriteLine($"Another program still uses the previous version of a file. {ClosePrograms} to see the current event texts.");
            }

            if (!startService)
            {
                output.WriteLine($"Start the service with 'sc.exe start {ServiceName}'.");
            }
        }

        private static bool IsIgnorableStopFailure(string[] arguments, string output) =>
            arguments.Length > 0 &&
            string.Equals(arguments[0], "stop", StringComparison.OrdinalIgnoreCase) &&
            (output.Contains("1060", StringComparison.OrdinalIgnoreCase) || output.Contains("1062", StringComparison.OrdinalIgnoreCase));

        private static string Quote(string value) => $"\"{value}\"";

        internal static ProcessResult RunProcess(string fileName, params string[] arguments)
        {
            using var process = new Process();
            process.StartInfo.FileName = fileName;
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.RedirectStandardOutput = true;
            process.StartInfo.RedirectStandardError = true;
            foreach (var argument in arguments)
            {
                process.StartInfo.ArgumentList.Add(argument);
            }

            process.Start();
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            return new ProcessResult(process.ExitCode, output);
        }

        private static void RunSc(params string[] arguments)
        {
            var result = RunProcess("sc.exe", arguments);
            if (result.ExitCode != 0 && !IsIgnorableStopFailure(arguments, result.Output))
            {
                throw new InvalidOperationException($"sc.exe {string.Join(' ', arguments)} failed with exit code {result.ExitCode}.{Environment.NewLine}{result.Output}");
            }
        }

        private static bool ServiceExists()
        {
            var result = RunProcess("sc.exe", "query", ServiceName);
            return result.ExitCode == 0;
        }

        /// <summary>Stops the service and waits until its process has ended.</summary>
        /// <remarks>
        /// sc.exe returns as soon as the stop is pending, and Windows can report the service as stopped
        /// while its process still ends. Until then the process uses the files that an upgrade replaces.
        /// </remarks>
        private static void StopService()
        {
            RunSc("stop", ServiceName);

            // The service manager no longer knows the process of a stopped service, so it is found by
            // name. Services run in session 0.
            var name = Path.GetFileNameWithoutExtension(GetCurrentExecutablePath());
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    if (process.Id != Environment.ProcessId && process.SessionId == 0 && !process.WaitForExit(StopTimeout))
                    {
                        throw new TimeoutException($"The {ServiceName} process {process.Id} did not end within {StopTimeout.TotalSeconds} seconds.");
                    }
                }
            }
        }

        private static void Uninstall(string[] args, TextWriter output)
        {
            var removeFiles = HasOption(args, "--remove-files");
            var removeEvents = HasOption(args, "--remove-events");
            var installDirectory = Path.GetFullPath(GetOption(args, "--install-dir") ?? GetDefaultInstallDirectory());
            var serviceExists = ServiceExists();
            if (serviceExists)
            {
                StopService();
            }

            // Key retirement is the assurance boundary for a TPM-hardened deployment. Do not
            // remove the service if its key could not be deleted; a stopped service is safer than
            // claiming a successful clearance while TPM material remains available.
            if (!TpmBaselineIntegrity.TryRetire(new Settings(), out var retirementReason))
            {
                throw new InvalidOperationException(retirementReason);
            }

            var logFile = EventProviderInstaller.Remove(installDirectory, removeEvents);
            if (logFile is not null && !removeEvents)
            {
                output.WriteLine($"The recorded events remain in '{logFile}'. A new installation continues this log. To delete it, run uninstall with --remove-events.");
            }
            else if (logFile is not null)
            {
                output.WriteLine($"Windows still uses the event log file '{logFile}'. {ClosePrograms}, then run uninstall again. If the file remains, delete it after a restart.");
            }

            if (serviceExists)
            {
                RunSc("delete", ServiceName);
            }

            if (removeFiles && Directory.Exists(installDirectory) && !FilesInUse.DeleteDirectory(installDirectory))
            {
                output.WriteLine($"Files in '{installDirectory}' are still in use. {ClosePrograms}. Windows deletes the files at the next restart.");
            }

            output.WriteLine($"{ServiceName} was removed.");
        }

        private static void WriteUsage()
        {
            Console.WriteLine("WinFIMLog self-installer");
            Console.WriteLine();
            Console.WriteLine("Usage:");
            Console.WriteLine("  WinFIMLog.exe install [--install-dir <path>] [--start] [--quiet]");
            Console.WriteLine("  WinFIMLog.exe uninstall [--install-dir <path>] [--remove-files] [--remove-events] [--quiet]");
            Console.WriteLine();
            Console.WriteLine("  --remove-events    Also delete the recorded events. They remain otherwise.");
            Console.WriteLine("  --quiet            Write errors only. The exit code is 0 on success and 1 on failure.");
            Console.WriteLine();
            Console.WriteLine("Aliases:");
            Console.WriteLine("  -i, --install      Install or update the Windows Service");
            Console.WriteLine("  -u, --uninstall    Stop and remove the Windows Service");
        }

        internal sealed record ProcessResult(int ExitCode, string Output);
    }
}
