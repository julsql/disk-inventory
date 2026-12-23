using DiskCore;

namespace DiskCore.Tests;

public class CoreTests : Fixture
{
    private static string[] Paths(IEnumerable<FileRow> rows) => rows.Select(r => r.Path).ToArray();
    private static string[] Names(IEnumerable<FileRow> rows) =>
        rows.Select(r => r.Name).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void HashIsSha256()
    {
        Write("A/abc.txt", "abc");
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            FileHasher.Sha256(At("A/abc.txt")));
    }

    [Fact]
    public void ExcludesNoise()
    {
        Write("A/.DS_Store", "x");
        Write("A/._photo.jpg", "x");
        Write("A/.Trashes/old.txt", "x");
        Write("A/Lib.photoslibrary/resources/derivatives/t.jpg", "x");
        Write("A/Lib.photoslibrary/originals/p.jpg", "x");
        Write("A/.hidden", "x");
        Assert.Equal(2, Scan("A").Files);
    }

    [Fact]
    public void CompareAndRedundancy()
    {
        Write("A/same.txt", "same");
        Write("A/moved.txt", "moved");
        Write("A/only-a.txt", "only a");
        Write("A/copy1.txt", "dup");
        Write("A/copy2.txt", "dup");
        Write("A/conflict.txt", "version a");
        Write("A/empty", "");
        Write("B/same.txt", "same");
        Write("B/folder/moved.txt", "moved");
        Write("B/conflict.txt", "version b");
        Scan("A");
        Scan("B");
        var (a, b) = (Id("A"), Id("B"));

        Assert.Equal(["conflict.txt", "copy1.txt", "copy2.txt", "only-a.txt"],
            Paths(Database.Compare(a, b, Comparison.OnlyFirst)));
        Assert.Equal(["conflict.txt"], Paths(Database.Compare(a, b, Comparison.OnlySecond)));
        Assert.Equal(["folder/moved.txt", "same.txt"],
            Database.Compare(a, b, Comparison.Common).Select(r => r.Note));
        Assert.Equal(["conflict.txt"], Paths(Database.Compare(a, b, Comparison.Conflicts)));
        Assert.Equal(["copy1.txt", "copy2.txt"], Database.Duplicates(null).Select(r => r.Name));
        Assert.Equal(4, Database.UnderReplicated(a, 2).Count);
        Assert.Equal(5, Database.UnderReplicated(null, 2).Count);
    }

    [Fact]
    public void CopyCountsFilterAndTree()
    {
        Write("A/solo/one.jpg", "one");
        Write("A/mix/two.txt", "two");
        Write("A/mix/local.txt", "local");
        Write("A/mix/local bis.txt", "local");
        Write("B/two.txt", "two");
        Scan("A");
        Scan("B");
        var rows = Database.AllFiles();

        // Un doublon sur le même disque reste « sans copie ».
        string[] unsaved = ["local bis.txt", "local.txt", "one.jpg"];
        Assert.Equal(unsaved, Names(new FileFilter(Copies: CopyFilter.None).Apply(rows)));
        Assert.Equal(unsaved, Names(Database.UnderReplicated(null, 2)));

        Assert.Equal(["txt", "jpg"], new TypeFilter().Formats(rows).Select(f => f.Name));
        Assert.Equal(["one.jpg"], Names(new TypeFilter(Category.Photos).Apply(rows)));
        Assert.Equal(4, new TypeFilter(Format: "txt").Apply(rows).Count);

        var diskA = Tree.Build(rows).Single(n => n.Name == "A");
        var folders = diskA.Children!;
        Assert.Equal("Aucune copie", folders.Single(n => n.Name == "solo").Status);
        Assert.Equal("2 sur 3 sans copie", folders.Single(n => n.Name == "mix").Status);
        Assert.Equal(3, diskA.Alone);
        Assert.Equal("Tout est copié (2 disques)", Tree.Build(rows).Single(n => n.Name == "B").Status);

        var solo = folders.Single(n => n.Name == "solo");
        var file = solo.Children!.Single();
        Assert.Equal("solo/one.jpg", file.RelativePath);
        Assert.Equal([solo.Id, file.Id],
            Tree.Selected(new HashSet<string> { solo.Id, file.Id }, [diskA]).Select(n => n.Id));
    }

    [Fact]
    public void ExportImportKeepsMostRecentScan()
    {
        Write("A/one.txt", "one");
        Scan("A");
        var export = At("export.inventaire");
        Database.Export(export);

        using var other = new Database(At("other.sqlite"));
        Assert.Equal(["A"], other.Import(export).Added);
        Assert.Equal(["one.txt"], other.AllFiles().Select(r => r.Name));
        Assert.Equal(["A"], other.Import(export).Skipped);

        Write("A/two.txt", "two");
        Scan("A");
        Database.Export(export);
        Assert.Equal(["A"], other.Import(export, new HashSet<string> { "A" }).Skipped);
        Assert.Equal(["A"], other.Import(export).Updated);
        Assert.Equal(2, other.AllFiles().Count);

        Database.Execute("UPDATE disks SET status='interrompu', last_scan_at=1e12");
        Database.Export(export);
        Assert.Equal(["A"], other.Import(export).Skipped);
    }

    [Fact]
    public void ImportRejectsInvalidFile()
    {
        Write("A/junk.inventaire", "ceci n'est pas une base");
        Assert.Throws<DiskException>(() => Database.Import(At("A/junk.inventaire")));
        Assert.Throws<DiskException>(() => Database.Import(At("absent")));
    }

    [Fact]
    public void RescanIsIncrementalAndPurgesDeletedFiles()
    {
        Write("A/keep.txt", "keep");
        Write("A/gone.txt", "gone");
        Scan("A");
        File.Delete(At("A/gone.txt"));
        var report = Scan("A");
        Assert.Equal((0, 1), (report.Hashed, report.Removed));
        Assert.Equal(["keep.txt"], Names(Database.Search("")));
    }

    [Fact]
    public void VerifyFlagsSilentCorruption()
    {
        var date = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Write("A/photo.raw", "original");
        File.SetLastWriteTimeUtc(At("A/photo.raw"), date);
        Scan("A");
        var hash = Database.Search("photo")[0].Hash;
        Write("A/photo.raw", "0riginal");
        File.SetLastWriteTimeUtc(At("A/photo.raw"), date);
        Assert.Equal(1, Scan("A", verify: true).Corrupted);
        Assert.Equal(["CORROMPU"], Database.Problems().Select(r => r.Note));
        Assert.Equal(hash, Database.Search("photo")[0].Hash);
    }

    [Fact]
    public void UnreadableRootKeepsInventory()
    {
        Write("A/keep.txt", "keep");
        Scan("A");
        Directory.Delete(At("A"), true);
        Assert.ThrowsAny<IOException>(() => Scan("A"));
        Assert.Single(Database.Search("keep"));
        Assert.Equal("interrompu", Database.Disks()[0].Status);
    }

    [Fact]
    public void SearchEscapesWildcards()
    {
        Write("A/100%.txt", "a");
        Write("A/1000.txt", "b");
        Scan("A");
        Assert.Equal(["100%.txt"], Names(Database.Search("100%")));
    }

    [Fact]
    public void NfdNamesAreStoredNfcAndStillReadable()
    {
        Write("A/e\u0301te\u0301/x.txt", "x");
        Scan("A");
        var row = Database.AllFiles().Single();
        Assert.Equal("\u00e9t\u00e9/x.txt", row.Path);
        Assert.True(File.Exists(PathResolver.Resolve(At("A"), row.Path)));
    }
}
