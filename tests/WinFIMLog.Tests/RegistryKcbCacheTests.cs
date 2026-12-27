using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Jobs;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class RegistryKcbCacheTests
{
    [TestMethod]
    public void DeletedKcbHandleIsNoLongerResolvable()
    {
        var cache = new RegistryKcbCache();

        cache.Update(42, @"\REGISTRY\MACHINE\Software\WinFIMLog");
        Assert.IsTrue(cache.TryGet(42, out var path));
        Assert.AreEqual(@"\REGISTRY\MACHINE\Software\WinFIMLog", path);

        cache.Remove(42);

        Assert.IsFalse(cache.TryGet(42, out _));
    }

    [TestMethod]
    public void InvalidMappingsAreIgnored()
    {
        var cache = new RegistryKcbCache();

        cache.Update(0, @"\REGISTRY\MACHINE");
        cache.Update(42, string.Empty);

        Assert.IsFalse(cache.TryGet(0, out _));
        Assert.IsFalse(cache.TryGet(42, out _));
    }

    [TestMethod]
    public void CacheEvictsAMappingAtCapacity()
    {
        var cache = new RegistryKcbCache(2);
        cache.Update(1, "one");
        cache.Update(2, "two");

        cache.Update(3, "three");

        var retainedOldMappings = (cache.TryGet(1, out _) ? 1 : 0) +
                                  (cache.TryGet(2, out _) ? 1 : 0);
        Assert.AreEqual(1, retainedOldMappings);
        Assert.IsTrue(cache.TryGet(3, out _));
    }

    [TestMethod]
    public void AFullCacheKeepsTheNewestAndTheUsedMappings()
    {
        var cache = new RegistryKcbCache(100);
        cache.Update(1, "root");
        for (ulong handle = 2; handle <= 1000; handle++)
        {
            cache.Update(handle, $"key-{handle}");
            Assert.IsTrue(cache.TryGet(1, out _), $"The key in use was lost after {handle} keys.");
        }

        // Without its path, a change of a key cannot be matched to the monitored keys and is lost.
        Assert.AreEqual(40, Enumerable.Range(961, 40).Count(handle => cache.TryGet((ulong)handle, out _)));
    }

    [TestMethod]
    public void SeedingKeepsEveryOpenKeyEvenAboveTheInitialCapacity()
    {
        var cache = new RegistryKcbCache(2);
        var openKeys = Enumerable.Range(1, 100)
            .Select(handle => KeyValuePair.Create((ulong)handle, $"key-{handle}")).ToList();

        cache.Seed(openKeys);

        Assert.IsTrue(openKeys.All(key => cache.TryGet(key.Key, out var path) && path == key.Value));
    }

    [TestMethod]
    public void LiveChangesDuringTheListingAreNotOverwritten()
    {
        var cache = new RegistryKcbCache(2);
        cache.Update(1, "deleted");
        cache.BeginListing();
        cache.Remove(1);
        cache.Update(2, "reused");

        cache.Seed([new(1, "deleted"), new(2, "old"), new(3, "three"), new(4, "four")]);

        Assert.IsFalse(cache.TryGet(1, out _));
        Assert.IsTrue(cache.TryGet(2, out var path));
        Assert.AreEqual("reused", path);
        Assert.IsTrue(cache.TryGet(3, out _));
        Assert.IsTrue(cache.TryGet(4, out _));
    }

    [TestMethod]
    public void UpdatingExistingHandleDoesNotEvictAtCapacity()
    {
        var cache = new RegistryKcbCache(2);
        cache.Update(1, "old");
        cache.Update(2, "two");

        cache.Update(1, "new");

        Assert.IsTrue(cache.TryGet(1, out var path));
        Assert.AreEqual("new", path);
        Assert.IsTrue(cache.TryGet(2, out _));
    }
}
