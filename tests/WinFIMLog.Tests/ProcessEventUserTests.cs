using System;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Utils;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class ProcessEventUserTests
{
    private static readonly byte[] System = [1, 1, 0, 0, 0, 0, 0, 5, 18, 0, 0, 0];
    private static readonly byte[] DomainUser =
        [1, 5, 0, 0, 0, 0, 0, 5, 21, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 255, 255, 255, 255, 244, 1, 0, 0];

    [TestMethod]
    [DataRow(3)]
    [DataRow(4)]
    public void The_user_is_read_from_each_documented_layout(int version)
    {
        Assert.AreEqual("S-1-5-18", Read(Event(version, System), version));
        Assert.AreEqual("S-1-5-21-1-2-4294967295-500", Read(Event(version, DomainUser), version));
    }

    [TestMethod]
    public void An_event_without_a_user_has_none()
    {
        var data = Event(4, System);
        data.AsSpan(36, 8).Clear();

        Assert.IsNull(Read(data, 4));
    }

    [TestMethod]
    public void No_user_is_reported_when_the_program_name_does_not_follow_it()
    {
        Assert.IsNull(Read(Event(4, System, "other.exe"), 4));
        Assert.IsNull(Read(Event(3, System), 4));
        Assert.IsNull(Read(Event(4, System), 3));
    }

    [TestMethod]
    public void A_shortened_or_damaged_event_has_no_user()
    {
        var data = Event(4, DomainUser);
        // Without the end of the name there is no proof that the user was read from the right place.
        var nameEnd = data.Length - 2;
        foreach (var length in Enumerable.Range(0, nameEnd))
        {
            Assert.IsNull(Read(data[..length], 4));
        }

        data[53] = 255;
        Assert.IsNull(Read(data, 4));
    }

    private static string? Read(byte[] data, int version) =>
        ProcessEventUser.ReadSid(data, version, name => name == "cmd.exe");

    private static byte[] Event(int version, byte[] sid, string name = "cmd.exe") =>
    [
        .. Enumerable.Repeat((byte)7, version >= 4 ? 36 : 32),
        .. Enumerable.Repeat((byte)9, 16),
        .. sid,
        .. Encoding.UTF8.GetBytes(name), 0,
        // An empty command line.
        0, 0
    ];
}
