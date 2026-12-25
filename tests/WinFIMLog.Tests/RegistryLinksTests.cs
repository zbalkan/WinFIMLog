using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Configuration;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class RegistryLinksTests
{
    private const string Sid = @"HKEY_USERS\S-1-5-21-1-2-3-500";

    [TestMethod]
    [DataRow(@"HKEY_LOCAL_MACHINE\SYSTEM\CONTROLSET001\CONTROL\LSA", @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\CONTROL\LSA")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SYSTEM\ControlSet001", @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet")]
    [DataRow(Sid + @"_CLASSES\mscfile\shell", Sid + @"\Software\Classes\mscfile\shell")]
    [DataRow(Sid + "_Classes", Sid + @"\Software\Classes")]
    [DataRow(@"HKEY_USERS\.DEFAULT\Software\Example", @"HKEY_USERS\S-1-5-18\Software\Example")]
    public void A_real_path_gets_the_name_of_the_link(string real, string expected) =>
        Assert.AreEqual(expected, RegistryLinks.ToCommonPath(real, 1));

    [TestMethod]
    [DataRow(@"HKEY_LOCAL_MACHINE\SYSTEM\ControlSet002\Control\Lsa")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SYSTEM\ControlSet0011\Control")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SYSTEM\ControlSet01\Control")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SYSTEM\ControlSetX\Control")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Lsa")]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\Some_Classes\Example")]
    [DataRow(@"HKEY_USERS\Some_Classes\Example")]
    [DataRow(Sid + @"\Software\Classes\mscfile")]
    [DataRow("")]
    public void Any_other_path_is_unchanged(string path) =>
        Assert.AreEqual(path, RegistryLinks.ToCommonPath(path, 1));

    [TestMethod]
    public void Only_the_selected_control_set_is_the_current_one()
    {
        const string first = @"HKEY_LOCAL_MACHINE\SYSTEM\ControlSet001\Control";
        const string second = @"HKEY_LOCAL_MACHINE\SYSTEM\ControlSet002\Control";

        Assert.AreEqual(first, RegistryLinks.ToCommonPath(first, 2));
        Assert.AreEqual(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control", RegistryLinks.ToCommonPath(second, 2));
        Assert.AreEqual(first, RegistryLinks.ToCommonPath(first, 0));
    }

    [TestMethod]
    public void The_scope_matches_a_key_by_its_real_path()
    {
        var matcher = new RegistryScopeMatcher([@"HKEY_CURRENT_USER\Software\Classes\mscfile"],
            [@"HKEY_CURRENT_USER\Software\Classes\mscfile\excluded"]);

        Assert.IsTrue(matcher.IsMatch(Sid + @"_Classes\mscfile\shell"));
        Assert.IsFalse(matcher.IsMatch(Sid + @"_Classes\mscfile\excluded"));
        Assert.IsFalse(matcher.IsMatch(Sid + @"_Classes\exefile"));
    }

    [TestMethod]
    public void A_configured_real_path_still_matches() => Assert.IsTrue(
        new RegistryScopeMatcher([Sid + @"_Classes\mscfile"], []).IsMatch(Sid + @"_Classes\mscfile\shell"));
}
