using System;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class FileSystemSnapshotCancellationTests
{
    [TestMethod]
    public void Service_stop_ends_a_scan_between_two_files()
    {
        var root = Directory.CreateTempSubdirectory("winfimlog-scan-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "one.txt"), "one");
            File.WriteAllText(Path.Combine(root, "two.txt"), "two");
            using var stop = new CancellationTokenSource();
            var visited = 0;
            var source = new FileSystemSnapshotSource(1, _ =>
            {
                if (++visited == 2)
                {
                    stop.Cancel();
                }

                return true;
            });

            Assert.Throws<OperationCanceledException>(() => source.Capture([root], stop.Token));

            Assert.AreEqual(2, visited);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
