using DiskCore;

namespace DiskCore.Tests;

public class DuplicatesTests
{
    private static List<FileRow> Rows(params (string Disk, string Path, string Hash)[] files) =>
        [.. files.Select((f, i) => new FileRow(
            i, f.Disk, f.Disk, f.Path, Path.GetFileName(f.Path), 10,
            f.Hash.Length == 0 ? "" : new string(f.Hash[0], 64), DateTime.UnixEpoch, "", "", 0, 0))];

    private static IEnumerable<string> Paths(DuplicateGroup group) => group.Locations.Select(l => l.Path);

    [Fact]
    public void IdenticalFoldersHideTheirContent()
    {
        var report = Duplicates.Find(Rows(
            ("A", "photos/été/1.jpg", "1"), ("A", "photos/été/2.jpg", "2"),
            ("A", "sauvegarde/vacances/a.jpg", "1"), ("A", "sauvegarde/vacances/b.jpg", "2")), true);
        var group = Assert.Single(report.Folders);
        Assert.Equal(["photos", "sauvegarde"], Paths(group));
        Assert.Equal(20, group.Reclaimable);
        Assert.Empty(report.Files);
        Assert.Empty(report.Covered);
    }

    [Fact]
    public void FolderScatteredElsewhereIsCovered()
    {
        var report = Duplicates.Find(Rows(
            ("A", "vrac/1.jpg", "1"), ("A", "vrac/2.jpg", "2"),
            ("A", "x/1.jpg", "1"), ("A", "x/autre.jpg", "3"),
            ("A", "y/2.jpg", "2"), ("A", "y/autre.jpg", "4")), true);
        Assert.Empty(report.Folders);
        Assert.Equal(["vrac", "x", "y"], Paths(Assert.Single(report.Covered)));
        Assert.Equal(["vrac/1.jpg", "x/1.jpg", "vrac/2.jpg", "y/2.jpg"], report.Files.SelectMany(Paths));
    }

    [Fact]
    public void CopiesOnOtherDisksCountOnlyInGlobalMode()
    {
        var files = Rows(("A", "p/1.jpg", "1"), ("A", "p/2.jpg", "2"),
            ("B", "q/1.jpg", "1"), ("B", "q/2.jpg", "2"));
        Assert.Empty(Duplicates.Find(files, true).Folders);
        var group = Assert.Single(Duplicates.Find(files, false).Folders);
        Assert.Equal(["A", "B"], group.Locations.Select(l => l.DiskName));
    }

    [Fact]
    public void UnreadableFilePreventsIdenticalFolder()
    {
        var report = Duplicates.Find(Rows(
            ("A", "p/1", "1"), ("A", "p/2", "2"), ("A", "p/3", ""),
            ("A", "q/1", "1"), ("A", "q/2", "2")), true);
        Assert.Empty(report.Folders);
        Assert.Equal(["q", "p"], Paths(Assert.Single(report.Covered)));
        Assert.Empty(Duplicates.Find([], true).Files);
    }
}
