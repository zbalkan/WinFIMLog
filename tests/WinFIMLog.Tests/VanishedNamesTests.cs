using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFIMLog.FIM;

namespace WinFIMLog.Tests;

[TestClass]
public sealed class VanishedNamesTests
{
    private const ulong Root = 5;
    private const ulong Folder = 100;
    private const ulong Other = 101;
    private const ulong Item = 200;
    private const uint Closed = 0x80000000;
    private static readonly DateTimeOffset Start = new(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);

    // What exists after the entries.
    private readonly Dictionary<ulong, (ulong, string)?> existing = new()
    {
        [Folder] = (Root, "folder"),
        [Other] = (Root, "other")
    };

    [TestMethod]
    public void A_name_is_reported_once_although_every_entry_repeats_the_reasons()
    {
        var names = Find(
            Entry(1, Item, Folder, "a.exe", JournalEntry.Created),
            Entry(2, Item, Folder, "a.exe", JournalEntry.Created | 0x2),
            Entry(3, Item, Folder, "a.exe", JournalEntry.Created | 0x2 | Closed),
            Entry(4, Item, Folder, "a.exe", JournalEntry.Deleted),
            Entry(5, Item, Folder, "a.exe", JournalEntry.Deleted | Closed));

        Assert.AreSequenceEqual([new VanishedName(@"C:\folder\a.exe", false, At(1), At(4))], names);
    }

    [TestMethod]
    public void An_item_that_still_exists_is_not_reported() =>
        Assert.IsEmpty(Find(Entry(1, Item, Folder, "a.exe", JournalEntry.Created | Closed)));

    [TestMethod]
    public void An_older_file_has_no_time_of_creation() => Assert.AreSequenceEqual(
        [new VanishedName(@"C:\folder\a.exe", false, null, At(1))],
        Find(Entry(1, Item, Folder, "a.exe", JournalEntry.Deleted | Closed)));

    [TestMethod]
    public void A_file_that_was_moved_in_and_out_again_is_reported() => Assert.AreSequenceEqual(
        [new VanishedName(@"C:\other\a.exe", false, null, At(1)), new VanishedName(@"C:\folder\b.exe", false, At(2), At(3))],
        Find(
            Entry(1, Item, Other, "a.exe", JournalEntry.OldName),
            Entry(2, Item, Folder, "b.exe", JournalEntry.NewName),
            Entry(2, Item, Folder, "b.exe", JournalEntry.NewName | Closed),
            Entry(3, Item, Folder, "b.exe", JournalEntry.OldName),
            Entry(4, Item, Other, "a.exe", JournalEntry.NewName | Closed)));

    [TestMethod]
    public void A_file_in_folders_that_are_gone_has_its_path()
    {
        const ulong outer = 300;
        const ulong inner = 301;

        var names = Find(
            Entry(1, outer, Folder, "outer", JournalEntry.Created | Closed, isFolder: true),
            Entry(2, inner, outer, "inner", JournalEntry.Created | Closed, isFolder: true),
            Entry(3, Item, inner, "a.exe", JournalEntry.Created | Closed),
            Entry(4, Item, inner, "a.exe", JournalEntry.Deleted | Closed),
            Entry(5, inner, outer, "inner", JournalEntry.Deleted | Closed, isFolder: true),
            Entry(6, outer, Folder, "outer", JournalEntry.Deleted | Closed, isFolder: true));

        Assert.AreSequenceEqual([@"C:\folder\outer\inner\a.exe", @"C:\folder\outer\inner", @"C:\folder\outer"],
            names.Select(name => name.Path));
    }

    [TestMethod]
    public void The_path_is_the_one_at_that_time_although_the_folder_was_renamed_later()
    {
        existing[Folder] = (Other, "renamed");

        var names = Find(
            Entry(1, Item, Folder, "a.exe", JournalEntry.Deleted | Closed),
            Entry(2, Folder, Root, "folder", JournalEntry.OldName, isFolder: true),
            Entry(3, Folder, Other, "renamed", JournalEntry.NewName | Closed, isFolder: true),
            Entry(4, Item + 1, Folder, "b.exe", JournalEntry.Deleted | Closed));

        Assert.AreSequenceEqual([@"C:\folder\a.exe", @"C:\folder", @"C:\other\renamed\b.exe"], names.Select(name => name.Path));
    }

    [TestMethod]
    public void The_hidden_folder_for_deleted_files_is_not_an_unknown_folder() => Assert.AreSequenceEqual(
        [new VanishedName(@"C:\folder\a.exe", false, At(1), At(2))],
        Find(
            Entry(1, Item, Folder, "a.exe", JournalEntry.Created | Closed),
            Entry(2, Item, Folder, "a.exe", JournalEntry.OldName),
            Entry(2, Item, 29, "00000000000000C82917A010", JournalEntry.NewName),
            Entry(2, Item, 29, "00000000000000C82917A010", JournalEntry.NewName | JournalEntry.Deleted | Closed)));

    [TestMethod]
    public void A_name_in_an_unknown_folder_is_counted()
    {
        var names = VanishedNames.Find([Entry(1, Item, 999, "a.exe", JournalEntry.Deleted)], "C:", _ => null, out var unknown);

        Assert.IsEmpty(names);
        Assert.AreEqual(1, unknown);
    }

    private static DateTimeOffset At(int second) => Start.AddSeconds(second);

    private static JournalEntry Entry(int second, ulong file, ulong parent, string name, uint reason, bool isFolder = false) =>
        new(file, parent, name, reason, isFolder, At(second));

    private List<VanishedName> Find(params JournalEntry[] entries)
    {
        var names = VanishedNames.Find(entries, "C:", file => existing.GetValueOrDefault(file), out var unknown);
        Assert.AreEqual(0, unknown);
        return names;
    }
}
