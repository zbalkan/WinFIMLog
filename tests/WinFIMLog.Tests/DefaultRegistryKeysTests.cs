using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Configuration;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class DefaultRegistryKeysTests
{
    // Windows reports a change under the key, so the default must be the key and not the value in it.
    [TestMethod]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\sethc.exe", DisplayName = "Debugger")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows Defender", DisplayName = "DisableAntiSpyware")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Enum\USBSTOR\Disk&Ven_A&Prod_B", DisplayName = "USB storage")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\Scripts\Startup\0\0", DisplayName = "Startup script")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\Scripts\Shutdown\0\0", DisplayName = "Shutdown script")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", DisplayName = "Policy value Shell")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node\Microsoft\Command Processor", DisplayName = "Autorun, 32-bit")]
    [DataRow(@"HKEY_CURRENT_USER\Software\Microsoft\Command Processor", DisplayName = "Autorun of a user")]
    [DataRow(@"HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\Winlogon", DisplayName = "Shell of a user")]
    [DataRow(@"HKEY_CURRENT_USER\Control Panel\Desktop", DisplayName = "SCRNSAVE.EXE")]
    [DataRow(@"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\Control Panel\Desktop", DisplayName = "SCRNSAVE.EXE by policy")]
    [DataRow(@"HKEY_CURRENT_USER\Software\Classes\exefile\shell\runas\command", DisplayName = "IsolatedCommand")]
    [DataRow(@"HKEY_CURRENT_USER\Software\Microsoft\Internet Explorer\UrlSearchHooks", DisplayName = "UrlSearchHooks")]
    [DataRow(@"HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\Terminal Server\Install\Software\Microsoft\Windows\CurrentVersion\Run", DisplayName = "Terminal Server Run")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", DisplayName = "Shell, Taskman, System")]
    [DataRow(@"HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\Windows", DisplayName = "Load, Run")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Lsa\FipsAlgorithmPolicy", DisplayName = "FIPS")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Command Processor", DisplayName = "Autorun, 64-bit")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnceEx\0001\Depend", DisplayName = "RunOnceEx")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Windows", DisplayName = "AppInit_DLLs")]
    [DataRow(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Policies\System", DisplayName = "Policy value Shell of a user")]
    [DataRow(@"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\System\Scripts\Logon\0\0", DisplayName = "Logon script of a user")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Active Setup\Installed Components\{A}", DisplayName = "StubPath")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node\Microsoft\Windows\CurrentVersion\RunOnceEx\0001\Depend", DisplayName = "RunOnceEx, 32-bit")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node\Microsoft\Windows NT\CurrentVersion\Windows", DisplayName = "AppInit_DLLs, 32-bit")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node\Microsoft\Active Setup\Installed Components\{A}", DisplayName = "StubPath, 32-bit")]
    public void The_defaults_include_the_key_that_Windows_uses(string key) =>
        Assert.IsTrue(new RegistryScopeMatcher(Settings.DefaultMonitoredKeys, []).IsMatch(key), key);

    // The defaults do not monitor these keys. The exclusion counts when somebody monitors a key above them.
    [TestMethod]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Perflib\009", false, DisplayName = "Counter names")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node\Microsoft\Windows NT\CurrentVersion\Perflib\009", false, DisplayName = "Counter names, 32-bit")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\Dnscache\Performance", true, DisplayName = "DLL of a service, loaded for its counters")]
    public void The_performance_counter_lists_are_excluded(string key, bool monitored) =>
        Assert.AreEqual(monitored, new RegistryScopeMatcher([@"HKEY_LOCAL_MACHINE\SOFTWARE", @"HKEY_LOCAL_MACHINE\SYSTEM"],
            Settings.DefaultExcludedKeys).IsMatch(key), key);

    [TestMethod]
    public void No_default_is_already_part_of_another()
    {
        var keys = Settings.DefaultMonitoredKeys;
        var redundant = keys.Where((key, index) => new RegistryScopeMatcher(keys.Where((_, other) => other != index), []).IsMatch(key));
        Assert.AreEqual(string.Empty, string.Join(Environment.NewLine, redundant));
    }
}
