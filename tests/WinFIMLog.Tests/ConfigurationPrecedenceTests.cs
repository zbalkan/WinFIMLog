using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Configuration;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class ConfigurationPrecedenceTests
{
    [TestMethod]
    public void Policy_overrides_preference() => Assert.AreEqual("policy", ConfigurationPrecedence.Resolve("policy", "preference"));

    [TestMethod]
    public void Policy_removal_reveals_preference() => Assert.AreEqual("preference", ConfigurationPrecedence.Resolve(null, "preference"));

    [TestMethod]
    public void A_value_that_is_set_nowhere_has_no_result() => Assert.IsNull(ConfigurationPrecedence.Resolve(null, null));
}
