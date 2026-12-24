using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class ServiceInstallerTests
{
    [TestMethod]
    [DataRow("SERVICE_NAME: WinFIMLog\r\n        STATE              : 4  RUNNING\r\n        PID                : 2752\r\n        FLAGS              :\r\n", 2752)]
    [DataRow("SERVICE_NAME: WinFIMLog\r\n        STATE              : 1  STOPPED\r\n        PID                : 0\r\n        FLAGS              :\r\n", null)]
    [DataRow("[SC] EnumQueryServicesStatus:OpenService FAILED 1060:\r\n\r\nThe specified service does not exist as an installed service.\r\n", null)]
    public void Process_id_is_read_only_from_a_running_service(string output, int? expected) =>
        Assert.AreEqual(expected, ServiceInstaller.ParseProcessId(output));
}
