using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Configuration;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class DefaultExcludedPathsTests
{
    [TestMethod]
    [DataRow(@"%SystemRoot%\System32\dhcp\j50.log", DisplayName = "DHCP server database")]
    [DataRow(@"%SystemRoot%\System32\wins\wins.mdb", DisplayName = "WINS database")]
    [DataRow(@"%SystemRoot%\System32\CertLog\probe.edb", DisplayName = "Certification authority database")]
    [DataRow(@"%SystemRoot%\System32\LServer\TLSLic.edb", DisplayName = "Remote Desktop licensing database")]
    [DataRow(@"%SystemRoot%\System32\spp\store\2.0\data.dat", DisplayName = "Windows licensing database")]
    [DataRow(@"%SystemRoot%\System32\wbem\Repository\OBJECTS.DATA", DisplayName = "WMI database")]
    [DataRow(@"%SystemRoot%\System32\SleepStudy\user-not-present-trace.etl.bak", DisplayName = "Power log")]
    [DataRow(@"%ProgramData%\Microsoft\Windows Defender\Scans\mpenginedb.db-shm", DisplayName = "Defender scan database")]
    [DataRow(@"%ProgramData%\Microsoft\Windows Defender\Support\MPLog.bin", DisplayName = "Defender log")]
    [DataRow(@"%ProgramData%\Microsoft\Windows Defender\Definition Updates\Backup\mpasbase.vdm", DisplayName = "Defender signatures")]
    [DataRow(@"%ProgramData%\Microsoft\Search\Data\Applications\Windows\Windows.edb", DisplayName = "Search database")]
    public void Logs_and_databases_that_always_change_are_excluded(string path) =>
        Assert.IsTrue(PathScopeMatcher.IsWithinAny(Settings.DefaultExcludedPaths, path), path);

    // These are close to an excluded folder, but a change in them can be an attack.
    [TestMethod]
    [DataRow(@"%SystemRoot%\System32\dns\example.com.dns", DisplayName = "DNS zone")]
    [DataRow(@"%SystemRoot%\System32\dhcpcsvc.dll", DisplayName = "Program file with a similar name")]
    [DataRow(@"%SystemRoot%\System32\spp\plugin.dll", DisplayName = "Next to the licensing database")]
    [DataRow(@"%SystemRoot%\System32\wbem\wbemcomn.dll", DisplayName = "DLL that WMI loads")]
    [DataRow(@"%SystemRoot%\System32\wbem\AutoRecover\A.mof", DisplayName = "WMI definition that is loaded again")]
    [DataRow(@"%SystemRoot%\SysWOW64\wbem\wbemcomn.dll", DisplayName = "DLL that 32-bit WMI loads")]
    [DataRow(@"%SystemRoot%\SysWOW64\sru\tool.exe", DisplayName = "Folder that only exists in System32")]
    [DataRow(@"%SystemRoot%\System32\MsDtc\Trace\msdtcvtr.bat", DisplayName = "Script in a log folder")]
    [DataRow(@"%ProgramFiles%\Windows Defender\MsMpEng.exe", DisplayName = "Defender program")]
    [DataRow(@"%ProgramData%\Microsoft\Windows Defender\Platform\4.18\MsMpEng.exe", DisplayName = "Updated Defender program")]
    public void Programs_and_configuration_are_not_excluded(string path) =>
        Assert.IsFalse(PathScopeMatcher.IsWithinAny(Settings.DefaultExcludedPaths, path), path);
}
