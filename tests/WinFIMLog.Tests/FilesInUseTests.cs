using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class FilesInUseTests
{
    [TestMethod]
    public void A_file_that_is_free_is_replaced() => InDirectory(directory =>
    {
        var (source, target) = Files(directory);

        FilesInUse.Copy(source, target);

        Assert.AreEqual("new", File.ReadAllText(target));
        Assert.HasCount(2, Directory.GetFiles(directory));
    });

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void A_file_in_use_is_replaced_and_deleted_later() => InDirectory(directory =>
    {
        var (source, target) = Files(directory);
        // Like a loaded DLL: it can be renamed, but not overwritten.
        using (var use = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            FilesInUse.Copy(source, target);

            Assert.AreEqual("new", File.ReadAllText(target));
            Assert.AreEqual("old", new StreamReader(use).ReadToEnd(), "The program keeps its own version.");
        }

        FilesInUse.DeleteSetAside(directory);
        Assert.IsFalse(Directory.GetFiles(directory).Any(x => x.EndsWith(FilesInUse.AsideExtension, StringComparison.Ordinal)));
    });

    [TestMethod]
    public void Only_files_that_the_installer_set_aside_are_cleaned_up() => InDirectory(directory =>
    {
        var foreign = Path.Combine(directory, "settings.old");
        var aside = Path.Combine(directory, $"target.dll.{Guid.NewGuid():N}{FilesInUse.AsideExtension}");
        File.WriteAllText(foreign, "keep");
        File.WriteAllText(aside, "old");

        FilesInUse.DeleteSetAside(directory);

        Assert.IsTrue(File.Exists(foreign));
        Assert.IsFalse(File.Exists(aside));
    });

    [TestMethod]
    public void A_missing_source_is_an_error_and_keeps_the_target() => InDirectory(directory =>
    {
        var (_, target) = Files(directory);

        Assert.Throws<FileNotFoundException>(() => FilesInUse.Copy(Path.Combine(directory, "missing"), target));
        Assert.AreEqual("old", File.ReadAllText(target));
    });

    [TestMethod]
    public void A_directory_without_files_in_use_is_deleted() => InDirectory(directory =>
    {
        _ = Files(Directory.CreateDirectory(Path.Combine(directory, "sub")).FullName);

        Assert.IsTrue(FilesInUse.DeleteDirectory(directory));
        Assert.IsFalse(Directory.Exists(directory));
    });

    private static (string Source, string Target) Files(string directory)
    {
        var source = Path.Combine(directory, "source.dll");
        var target = Path.Combine(directory, "target.dll");
        File.WriteAllText(source, "new");
        File.WriteAllText(target, "old");
        return (source, target);
    }

    private static void InDirectory(Action<string> test)
    {
        var directory = Directory.CreateTempSubdirectory("winfimlog-files-").FullName;
        try
        {
            test(directory);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
