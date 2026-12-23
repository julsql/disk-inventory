using DiskCore;

namespace DiskCore.Tests;

public class DeletionTests : Fixture
{
    private readonly List<string> _trashed = [];

    private void Delete(string path, params string[] mounted) =>
        Database.Delete("A", path,
            (mounted.Length == 0 ? ["A"] : mounted).ToDictionary(name => name, At),
            target =>
            {
                _trashed.Add(Path.GetFileName(target));
                if (Directory.Exists(target)) Directory.Delete(target, true);
                else File.Delete(target);
            });

    [Fact]
    public void DeletesADuplicateFolderButNeverTheLastOne()
    {
        Write("A/x/1", "un");
        Write("A/x/2", "deux");
        Write("A/y/1", "un");
        Write("A/y/2", "deux");
        Scan("A");
        Delete("x");
        Assert.Equal(["y/1", "y/2"], Database.AllFiles().Select(r => r.Path));
        Assert.Throws<DiskException>(() => Delete("y"));
        Assert.Throws<DiskException>(() => Delete(""));
        Assert.Equal(["x"], _trashed);
    }

    [Fact]
    public void RefusesAFolderChangedSinceTheScan()
    {
        Write("A/x/1", "un");
        Write("A/y/1", "un");
        Scan("A");
        Write("A/x/nouveau", "pas inventorié");
        Assert.Throws<DiskException>(() => Delete("x"));
        Assert.Empty(_trashed);
    }

    [Fact]
    public void TheOtherCopyMustBePluggedAndStillThere()
    {
        Write("A/1", "un");
        Write("B/1", "un");
        Scan("A");
        Scan("B");
        Assert.Throws<DiskException>(() => Delete("1"));
        File.Delete(At("B/1"));
        Assert.Throws<DiskException>(() => Delete("1", "A", "B"));
        Write("B/1", "un");
        Scan("B");
        Delete("1", "A", "B");
        Assert.Equal(["1"], _trashed);
    }
}
