using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.Snapshots;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class MftFileListTests
{
    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void The_file_table_and_the_folders_give_the_same_paths()
    {
        var root = new DirectoryInfo(Path.GetFullPath(Directory.CreateTempSubdirectory("winfimlog-mft-").FullName));
        try
        {
            var folder = root.CreateSubdirectory("folder with a long name");
            for (var index = 0; index < 50; index++)
            {
                File.WriteAllText(Path.Combine(folder.FullName, $"a file with a long name {index}.txt"), "content");
            }

            File.WriteAllText(Path.Combine(folder.FullName, "excluded.log"), "excluded");
            var excluded = root.CreateSubdirectory("excluded folder").FullName;
            File.WriteAllText(Path.Combine(excluded, "file.txt"), "excluded");
            Run("cmd.exe", $"/c mklink /h \"{Path.Combine(root.FullName, "second name.txt")}\" \"{Path.Combine(folder.FullName, "a file with a long name 0.txt")}\"");
            Run("cmd.exe", $"/c mklink /j \"{Path.Combine(root.FullName, "link")}\" \"{folder.FullName}\"");
            FlushVolume(root.FullName);

            var listed = Read(root.FullName, name => name.EndsWith(".log", StringComparison.Ordinal),
                path => !path.StartsWith(excluded, StringComparison.Ordinal));

            // A link is listed, but not the content behind it.
            var expected = root.EnumerateFileSystemInfos("*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = 0
            }).Select(item => item.FullName).Where(path => !path.EndsWith(".log", StringComparison.Ordinal))
                .Where(path => !path.StartsWith(excluded, StringComparison.Ordinal))
                .Where(path => !path.StartsWith(Path.Combine(root.FullName, "link") + @"\", StringComparison.Ordinal))
                .Append(root.FullName);
            Assert.AreSequenceEqual(expected.Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));
        }
        finally
        {
            var link = Path.Combine(root.FullName, "link");
            if (Directory.Exists(link))
            {
                Directory.Delete(link);
            }

            root.Delete(true);
        }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void The_files_of_NTFS_itself_are_not_listed()
    {
        var volume = Path.GetPathRoot(Environment.SystemDirectory)!;

        var listed = Read(volume, _ => false, _ => true);

        Assert.Contains(path => path.Equals(Path.Combine(Environment.SystemDirectory, "ntdll.dll"), StringComparison.OrdinalIgnoreCase), listed);
        Assert.DoesNotContain(Path.Combine(volume, "$MFT"), listed);
        Assert.DoesNotContain(path => path.StartsWith(Path.Combine(volume, "$Extend"), StringComparison.Ordinal), listed);
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void A_volume_that_does_not_exist_has_no_list()
    {
        var used = DriveInfo.GetDrives().Select(drive => drive.Name[0]).ToHashSet();
        var volume = $@"{Enumerable.Range('D', 23).Select(letter => (char)letter).First(letter => !used.Contains(letter))}:\";

        Assert.IsNull(MftFileList.TryRead(volume, [volume], _ => false, _ => true, NullLogger.Instance, CancellationToken.None));
    }

    /// <summary>Writes all changes of the volume to the disk, from which the file table is read.</summary>
    internal static void FlushVolume(string path) => Run("fsutil.exe", $"volume flush {Path.GetPathRoot(path)!.TrimEnd('\\')}");

    private static string[] Read(string root, Func<string, bool> hasExcludedExtension, Func<string, bool> isIncluded)
    {
        var paths = MftFileList.TryRead(Path.GetPathRoot(root)!, [root], hasExcludedExtension, isIncluded, NullLogger.Instance, CancellationToken.None);
        Assert.IsNotNull(paths);
        return [.. paths];
    }

    private static void Run(string program, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false })!;
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode, $"{program} {arguments}");
    }
}
