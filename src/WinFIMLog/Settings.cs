using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using WinFIMLog.Configuration;
using WinFIMLog.IO;
using WinFIMLog.Snapshots;

namespace WinFIMLog
{
    /// <summary>Reads the configuration from the registry and publishes it as one immutable generation.</summary>
    public sealed class Settings
    {
        internal static readonly string[] DefaultExcludedPaths =
        [
            @"%SystemRoot%\System32\winevt",
            @"%SystemRoot%\System32\sru",
            @"%SystemRoot%\System32\config",
            @"%SystemRoot%\System32\catroot2",
            @"%SystemRoot%\System32\LogFiles",
            @"%SystemRoot%\System32\wbem",
            @"%SystemRoot%\System32\WDI\LogFiles",
            @"%SystemRoot%\System32\Microsoft\Protect\Recovery",
            @"%SystemRoot%\System32\dhcp",
            @"%SystemRoot%\System32\wins",
            @"%SystemRoot%\System32\CertLog",
            @"%SystemRoot%\System32\LServer",
            @"%SystemRoot%\System32\spp\store",
            @"%SystemRoot%\System32\SleepStudy",
            @"%SystemRoot%\SysWOW64\winevt",
            @"%SystemRoot%\SysWOW64\sru",
            @"%SystemRoot%\SysWOW64\config",
            @"%SystemRoot%\SysWOW64\catroot2",
            @"%SystemRoot%\SysWOW64\LogFiles",
            @"%SystemRoot%\SysWOW64\wbem",
            @"%SystemRoot%\SysWOW64\WDI\LogFiles",
            @"%SystemRoot%\SysWOW64\Microsoft\Protect\Recovery",
            @"%ProgramFiles%\Windows Defender Advanced Threat Protection\Classification\Configuration",
            @"%ProgramFiles%\Microsoft OneDrive\StandaloneUpdater\logs",
            @"%ProgramData%\Microsoft\Windows Defender\Scans",
            @"%ProgramData%\Microsoft\Windows Defender\Support",
            @"%ProgramData%\Microsoft\Windows Defender\Definition Updates",
            @"%ProgramData%\Microsoft\Search\Data"
        ];

        internal static readonly string[] DefaultExcludedKeys =
        [
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Perflib",
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node\Microsoft\Windows NT\CurrentVersion\Perflib"
        ];

        internal static readonly string[] DefaultMonitoredKeys =
        [
            @"HKEY_LOCAL_MACHINE\SOFTWARE\WinFIMLog",
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows Defender",
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders",
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
            @"HKEY_LOCAL_MACHINE\System\CurrentControlSet\Control\Session Manager",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\RunServicesOnce",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\RunServices",
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run",
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\RunOnce",
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders",
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\Windows",
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run",
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Policies\System",
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\RunServicesOnce",
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\RunServices",
            @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL",
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Cryptography\Configuration\SSL\00010002",
            @"HKEY_CURRENT_USER\Software\Classes\Mscfile\Shell\Open\Command",
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\App Paths\Control.exe",
            @"HKEY_CURRENT_USER\Software\Classes\Exefile\Shell\Runas\Command",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Image File Execution Options",
            @"HKEY_LOCAL_MACHINE\System\CurrentControlSet\Enum\USBSTOR",
            @"HKEY_LOCAL_MACHINE\System\CurrentControlSet\Enum\USB",
            @"HKEY_CURRENT_USER\Environment",
            @"HKEY_CURRENT_USER\Control Panel\Desktop",
            @"HKEY_CURRENT_USER\Software\Microsoft\Command Processor",
            @"HKEY_CURRENT_USER\Software\Microsoft\Internet Explorer\Desktop\Components",
            @"HKEY_CURRENT_USER\Software\Microsoft\Internet Explorer\Explorer Bars",
            @"HKEY_CURRENT_USER\Software\Microsoft\Internet Explorer\Extensions",
            @"HKEY_CURRENT_USER\Software\Microsoft\Internet Explorer\UrlSearchHooks",
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\Terminal Server\Install\Software\Microsoft\Windows\CurrentVersion\Run",
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\Winlogon",
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Winlogon",
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\Run",
            @"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\Control Panel\Desktop",
            @"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\System\Scripts\Logoff",
            @"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\System\Scripts\Logon",
            @"HKEY_CURRENT_USER\Software\Wow6432Node\Microsoft\Internet Explorer\Explorer Bars",
            @"HKEY_CURRENT_USER\Software\Wow6432Node\Microsoft\Internet Explorer\Extensions",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Windows",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Command Processor",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Group Policy\Scripts\Shutdown",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Group Policy\Scripts\Startup",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Run",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\RunOnce",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\RunOnceEx",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Active Setup\Installed Components",
            @"HKEY_LOCAL_MACHINE\Software\Policies\Microsoft\Windows\System\Scripts\Logoff",
            @"HKEY_LOCAL_MACHINE\Software\Policies\Microsoft\Windows\System\Scripts\Logon",
            @"HKEY_LOCAL_MACHINE\Software\Policies\Microsoft\Windows\System\Scripts\Shutdown",
            @"HKEY_LOCAL_MACHINE\Software\Policies\Microsoft\Windows\System\Scripts\Startup",
            @"HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Command Processor",
            @"HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Internet Explorer\Explorer Bars",
            @"HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Internet Explorer\Extensions",
            @"HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Internet Explorer\Toolbar",
            @"HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Windows\CurrentVersion\Run",
            @"HKEY_LOCAL_MACHINE\Software\Wow6432Node\Microsoft\Windows\CurrentVersion\RunOnce",
            @"HKEY_LOCAL_MACHINE\System\CurrentControlSet\Control\LSA",
            @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Keyboard Layout",
            @"HKEY_CURRENT_USER\Keyboard Layout\Preload"
        ];

        private static readonly string[] DefaultMonitoredPaths =
        [
            @"%SystemRoot%\System32",
            @"%SystemRoot%\SysWOW64",
            @"%ProgramFiles%",
            @"%ProgramFiles(x86)%",
            @"%PROGRAMDATA%\Microsoft\Windows\Start Menu\Programs\Startup",
            @"%SYSTEMDRIVE%\Users\*\Downloads",
            @"%SYSTEMDRIVE%\Users\*\Documents\PowerShell",
            @"%SYSTEMDRIVE%\Users\*\Documents\WindowsPowerShell"
        ];

        private readonly Lock reloadLock = new();

        private EffectiveSettings current = new();

        /// <summary>
        ///     Creates the application settings managed by the host's dependency injection container.
        /// </summary>
        /// <exception cref="IOException">
        /// </exception>
        /// <exception cref="UnauthorizedAccessException">
        /// </exception>
        /// <exception cref="NotSupportedException">
        /// </exception>
        /// <exception cref="System.Security.SecurityException">
        /// </exception>
        public Settings()
        {
            _ = Directory.CreateDirectory(Directory.GetParent(DatabasePath)!.ToString());
            try
            {
                current = Read();
                Success = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                FailureReason = ex.Message;
                Success = false;
            }
        }

        internal Settings(EffectiveSettings initial)
        {
            current = initial;
            Success = true;
        }

        /// <inheritdoc cref="EffectiveSettings.CaptureQueueCapacity"/>
        public int CaptureQueueCapacity => Capture().CaptureQueueCapacity;

        /// <summary>
        ///     Path to LiteDB database file
        /// </summary>
        /// <exception cref="PlatformNotSupportedException">
        /// </exception>
        public string DatabasePath => $"{Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)}\\FIM\\fim.db";

        /// <inheritdoc cref="EffectiveSettings.EnableLocalDatabase"/>
        public bool EnableLocalDatabase => Capture().EnableLocalDatabase;

        /// <inheritdoc cref="EffectiveSettings.EnableRegistryMonitoring"/>
        public bool EnableRegistryMonitoring => Capture().EnableRegistryMonitoring;

        public string? FailureReason { get; }

        /// <inheritdoc cref="EffectiveSettings.HeartbeatInterval"/>
        public int HeartbeatInterval => Capture().HeartbeatInterval;

        /// <inheritdoc cref="EffectiveSettings.ScopeHash"/>
        public string ScopeHash => Capture().ScopeHash;

        /// <inheritdoc cref="EffectiveSettings.ScopeReresolutionInterval"/>
        public int ScopeReresolutionInterval => Capture().ScopeReresolutionInterval;

        /// <summary>
        ///     A flag that returns true if application loads the Settings successfully.
        /// </summary>
        public bool Success { get; }

        /// <inheritdoc cref="EffectiveSettings.TpmIntegrityPublicKey"/>
        public byte[] TpmIntegrityPublicKey => (byte[])Capture().TpmIntegrityPublicKey.Clone();

        public EffectiveSettings Capture() => Volatile.Read(ref current);

        /// <summary>Re-reads policy/preferences and atomically publishes a newly resolved scope.</summary>
        /// <returns>The previous and current hashes and whether effective scope changed.</returns>
        public (string PreviousHash, string CurrentHash, bool Changed) Reload()
        {
            lock (reloadLock)
            {
                return ReloadWithinLock();
            }
        }

        /// <summary>
        ///     Stores the locally generated TPM signing public key in the preference registry key,
        ///     then republishes the fully resolved settings generation. Any Group Policy value
        ///     continues to take precedence through the normal registry-resolution path.
        /// </summary>
        internal void StoreTpmIntegrityPublicKey(byte[] publicKey)
        {
            ArgumentNullException.ThrowIfNull(publicKey);
            lock (reloadLock)
            {
                Registry.WriteBinaryValue("TpmIntegrityPublicKey", publicKey);
                _ = ReloadWithinLock();
            }
        }

        private (string PreviousHash, string CurrentHash, bool Changed) ReloadWithinLock()
        {
            var previous = Capture();
            var next = Read();
            if (previous.CaptureQueueCapacity != next.CaptureQueueCapacity)
            {
                throw new ConfigurationValidationException(
                    "CaptureQueueCapacity is fixed at startup; restart the service to apply this change.");
            }

            Volatile.Write(ref current, next);
            return (previous.ScopeHash, next.ScopeHash, GenerationChanged(previous, next));
        }

        internal static bool GenerationChanged(EffectiveSettings left, EffectiveSettings right) => !(
            left.EnableLocalDatabase == right.EnableLocalDatabase &&
            left.EnableRegistryMonitoring == right.EnableRegistryMonitoring &&
            left.TpmIntegrityMode == right.TpmIntegrityMode &&
            left.TpmIntegrityPublicKey.SequenceEqual(right.TpmIntegrityPublicKey) &&
            left.HashLimitMB == right.HashLimitMB && left.HeartbeatInterval == right.HeartbeatInterval &&
            left.CaptureQueueCapacity == right.CaptureQueueCapacity &&
            left.WatcherBufferSizeKB == right.WatcherBufferSizeKB &&
            left.ScopeReresolutionInterval == right.ScopeReresolutionInterval &&
            left.FileSystemSnapshotInterval == right.FileSystemSnapshotInterval &&
            left.RegistrySnapshotInterval == right.RegistrySnapshotInterval &&
            string.Equals(left.ScopeHash, right.ScopeHash, StringComparison.Ordinal));

        internal void PublishForTest(EffectiveSettings next) => Volatile.Write(ref current, next);

        /// <summary>
        ///     Reads the effective settings. A value that is set nowhere is created with its default,
        ///     so that administrators can see it. Values of a Group Policy are never written.
        /// </summary>
        private EffectiveSettings Read()
        {
            if (string.IsNullOrEmpty(Registry.ReadStringValue("DatabasePath")))
            {
                Registry.WriteStringValue("DatabasePath", DatabasePath);
            }

            var configuredPaths = ReadList("MonitoredPaths", DefaultMonitoredPaths);
            var configuredExclusions = ReadList("ExcludedPaths", DefaultExcludedPaths);
            var monitoredPaths = ResolvePaths(configuredPaths);
            var excludedPaths = ResolvePaths(configuredExclusions);
            string[] excludedExtensions = [.. ReadList("ExcludedExtensions", [".log", ".evtx", ".etl", ".wal", ".db-wal", ".db"]).Order()];
            var enableRegistryMonitoring = ReadNumber("EnableRegistryMonitoring", 1) == 1;
            var tpmIntegrityMode = ReadTpmIntegrityMode();
            var tpmIntegrityPublicKey = Registry.ReadBinaryValue("TpmIntegrityPublicKey");

            var configuredKeys = ReadList("MonitoredKeys", DefaultMonitoredKeys).ToList();
            ScopeIdentity.EnsureConfigurationKeysMonitored(configuredKeys);
            string[] monitoredKeys = [.. configuredKeys.Order(StringComparer.OrdinalIgnoreCase)];
            string[] excludedKeys = [.. ReadList("ExcludedKeys", DefaultExcludedKeys).Order()];
            ConfigurationValidator.Validate(configuredPaths, configuredExclusions, monitoredKeys, excludedKeys);

            return new EffectiveSettings
            {
                MonitoredPaths = monitoredPaths,
                ExcludedPaths = excludedPaths,
                ExcludedExtensions = excludedExtensions,
                ExcludedExtensionsPattern = ExtensionPattern(excludedExtensions),
                MonitoredKeys = monitoredKeys,
                ExcludedKeys = excludedKeys,
                RegistryScopeMatcher = new RegistryScopeMatcher(monitoredKeys, excludedKeys),
                ScopeHash = ScopeIdentity.Compute(monitoredPaths, excludedPaths, excludedExtensions, monitoredKeys, excludedKeys),
                EnableRegistryMonitoring = enableRegistryMonitoring,
                TpmIntegrityMode = tpmIntegrityMode,
                TpmIntegrityPublicKey = tpmIntegrityPublicKey,
                HeartbeatInterval = ReadNumber("HeartbeatInterval", 60),
                CaptureQueueCapacity = ReadNumber("CaptureQueueCapacity", 8192, minimum: 1),
                WatcherBufferSizeKB = ReadNumber("WatcherBufferSizeKB", 64, minimum: 8, maximum: 64),
                ScopeReresolutionInterval = ReadNumber("ScopeReresolutionInterval", 30, minimum: 10),
                FileSystemSnapshotInterval = ReadNumber("FileSystemSnapshotInterval", 21600, minimum: 60),
                RegistrySnapshotInterval = ReadNumber("RegistrySnapshotInterval", 21600, minimum: 60),
                EnableLocalDatabase = ReadNumber("EnableLocalDatabase", 1) == 1,
                HashLimitMB = ReadNumber("HashLimitMB", 1024)
            };
        }

        private static Regex? ExtensionPattern(string[] extensions) => extensions.Length == 0 ? null
            : new Regex($"(?:{string.Join('|', extensions.Select(Regex.Escape))})$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static string[] ReadList(string name, string[] defaultValue)
        {
            if (Registry.EffectiveValueExists(name))
            {
                return Registry.ReadMultiStringValue(name);
            }

            Registry.WriteMultiStringValue(name, defaultValue);
            return defaultValue;
        }

        private static int ReadNumber(string name, int defaultValue, int minimum = int.MinValue, int maximum = int.MaxValue)
        {
            var value = Registry.ReadDwordValue(name);
            if (value == -1)
            {
                Registry.WriteDwordValue(name, defaultValue);
                value = defaultValue;
            }

            if (value < minimum || value > maximum)
            {
                throw new ConfigurationValidationException(maximum == int.MaxValue
                    ? $"{name} must be at least {minimum}."
                    : $"{name} must be between {minimum} and {maximum}.");
            }

            return value;
        }

        private static TpmIntegrityMode ReadTpmIntegrityMode()
        {
            var mode = (TpmIntegrityMode)ReadNumber("TpmIntegrityMode", (int)TpmIntegrityMode.Disabled);
            return Enum.IsDefined(mode) ? mode
                : throw new ConfigurationValidationException("TpmIntegrityMode is not a supported DWORD value.");
        }

        /// <summary>Expands variables such as %WINDIR% and wildcards such as C:\Users\*\Downloads.</summary>
        private static string[] ResolvePaths(string[] paths) =>
            [.. paths.Select(Environment.ExpandEnvironmentVariables).SelectMany(FileSystem.ResolveWildcardPath).Order()];
    }
}
