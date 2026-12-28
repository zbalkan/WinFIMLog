using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.FIM;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class ChangeBufferTests
{
    [TestMethod]
    public async Task A_change_waits_in_its_order_until_it_is_removed()
    {
        var buffer = new ChangeBuffer<FileSystemChange>();
        await buffer.Add(Change("1"));
        await buffer.Add(Change("2"));

        Assert.AreSequenceEqual(["1", "2"], buffer.Peek(2).Select(x => x.Entity));
        await buffer.Add(Change("3"));
        Assert.AreEqual(3, buffer.Count());

        buffer.Remove(2);

        Assert.AreSequenceEqual(["3"], buffer.Peek(10).Select(x => x.Entity));
    }

    private static FileSystemChange Change(string entity) => new() { Entity = entity };
}
