using System;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using WinFIMLog.Events;
using WinFIMLog.FIM;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class RegistryValueWriteTests
{
    [TestMethod]
    [DataRow(RegistryValueKind.String, "value\0", "value")]
    [DataRow(RegistryValueKind.String, "value", "value", DisplayName = "without a terminator")]
    [DataRow(RegistryValueKind.String, "shown\0hidden\0", "shown\0hidden", DisplayName = "text behind a terminator")]
    [DataRow(RegistryValueKind.ExpandString, "%TEMP%\0", "%TEMP%")]
    [DataRow(RegistryValueKind.MultiString, "a\0b\0\0", "a b")]
    [DataRow(RegistryValueKind.String, "", "")]
    public void Text_is_shown_as_written(RegistryValueKind kind, string data, string expected) =>
        Assert.AreEqual(expected, Write(kind, Encoding.Unicode.GetBytes(data)).ToText());

    [TestMethod]
    public void Numbers_are_shown_as_numbers()
    {
        Assert.AreEqual("-5", Write(RegistryValueKind.DWord, BitConverter.GetBytes(-5)).ToText());
        Assert.AreEqual("7", Write(RegistryValueKind.QWord, BitConverter.GetBytes(7L)).ToText());
    }

    [TestMethod]
    [DataRow(RegistryValueKind.DWord)]
    [DataRow(RegistryValueKind.QWord)]
    [DataRow(RegistryValueKind.String)]
    [DataRow(RegistryValueKind.MultiString)]
    [DataRow(RegistryValueKind.Binary)]
    [DataRow(RegistryValueKind.Unknown)]
    public void Data_that_does_not_fit_its_type_is_shown_as_bytes(RegistryValueKind kind) =>
        Assert.AreEqual("01 02 03", Write(kind, [1, 2, 3]).ToText());

    [TestMethod]
    public void Long_data_is_incomplete()
    {
        var write = new RegistryValueWrite((int)RegistryValueKind.String, 5000, Encoding.Unicode.GetBytes("beginning"));

        Assert.IsFalse(write.IsComplete);
        Assert.AreEqual("beginning", write.ToText());
    }

    [TestMethod]
    public void A_nul_at_the_end_of_incomplete_text_is_not_its_terminator()
    {
        var write = new RegistryValueWrite((int)RegistryValueKind.String, 5000, Encoding.Unicode.GetBytes("beginning\0"));

        Assert.AreEqual("beginning\0", write.ToText());
    }

    private static RegistryValueWrite Write(RegistryValueKind kind, byte[] data) => new((int)kind, data.Length, data);

    [TestMethod]
    public void Long_data_is_shortened_once_and_shows_its_length()
    {
        var shortened = RegistryChange.Shorten(new string('a', 18_000_000));

        Assert.IsNotNull(shortened);
        Assert.IsLessThanOrEqualTo(EventFieldFormatter.MaximumValueLength, shortened.Length);
        Assert.Contains("original length 18000000", shortened);
        Assert.AreEqual(shortened, EventFieldFormatter.FormatValue(shortened));
        Assert.AreEqual("line\n", RegistryChange.Shorten("line\n"));
    }
}
