using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.FIM;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class ChangeBufferTests
{
    [TestMethod]
    public async Task A_batch_that_could_not_be_stored_is_taken_first_again()
    {
        var buffer = new ChangeBuffer<FileSystemChange>();
        await buffer.Add(Change("1"));
        await buffer.Add(Change("2"));
        await buffer.Add(Change("3"));
        var failed = buffer.Take(2);
        await buffer.Add(Change("4"));

        buffer.Return(failed);

        Assert.AreEqual(4, buffer.Count());
        Assert.AreSequenceEqual(["1", "2", "3", "4"], buffer.Take(10).Select(x => x.Entity));
        Assert.AreEqual(0, buffer.Count());
    }

    private static FileSystemChange Change(string entity) => new() { Entity = entity };
}
