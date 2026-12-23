using DiskCore;

namespace DiskCore.Tests;

public class CopierTests : Fixture
{
    private CopyJob Job(bool skipExisting = false)
    {
        Directory.CreateDirectory(At("B"));
        Scan("A");
        Database.CreateCopy(Database.AllFiles(), Volume("B"), "/Sauvegarde/", skipExisting);
        return Database.CopyJobs()[0];
    }

    private void Run(CopyJob job, Func<string, string?>? current = null) =>
        new Copier(Database).Run(
            job, Volume("A"), Volume("B"), current ?? (root => Path.GetFileName(root)));

    private string Read(string path) => File.ReadAllText(At(path));
    private IEnumerable<string> Failures() => Database.CopyFailures().Select(f => f.Path);

    [Fact]
    public void CopiesFoldersAndUpdatesRedundancy()
    {
        Write("A/photos/été/one.txt", "one");
        Write("A/two.txt", "two");
        Run(Job());
        Assert.Equal("one", Read("B/Sauvegarde/photos/été/one.txt"));
        var done = Database.CopyJobs()[0];
        Assert.Equal((2, 0, 0, CopyStatus.Done), (done.Copied, done.Failed, done.Pending, done.Status));
        Assert.Empty(Database.UnderReplicated(null, 2));
    }

    [Theory]
    [InlineData("01234")] // reprise
    [InlineData("XXXXX")] // morceau abîmé : recopié
    public void ResumesPartialFile(string partial)
    {
        Write("A/big.txt", "0123456789");
        var job = Job();
        Write($"B/Sauvegarde/{Copier.PartialName("big.txt")}", partial);
        Run(job);
        Assert.Equal("0123456789", Read("B/Sauvegarde/big.txt"));
    }

    [Fact]
    public void FailuresAreListedWithoutOverwritingAndCanBeRetried()
    {
        Write("A/gone.txt", "gone");
        Write("A/kept.txt", "kept");
        Write("A/ok.txt", "ok");
        var job = Job();
        File.Delete(At("A/gone.txt"));
        Write("B/Sauvegarde/kept.txt", "autre contenu");
        Run(job);
        Assert.Equal(["gone.txt", "kept.txt"], Failures());
        Assert.Equal("autre contenu", Read("B/Sauvegarde/kept.txt"));
        Assert.Equal("ok", Read("B/Sauvegarde/ok.txt"));

        Write("A/gone.txt", "gone");
        Database.RetryCopy(job.Id);
        Run(Database.CopyJobs()[0]);
        Assert.Equal(["kept.txt"], Failures());
    }

    [Fact]
    public void DisconnectionKeepsFilesPending()
    {
        Write("A/one.txt", "one");
        var job = Job();
        Assert.Throws<CopyDisconnectedException>(
            () => Run(job, root => root.EndsWith('A') ? "A" : null));
        Assert.Equal(1, Database.CopyJobs()[0].Pending);
        Assert.Empty(Failures());
    }

    [Fact]
    public void SkipsContentAlreadyOnDestination()
    {
        Write("A/one.txt", "same");
        Write("B/ailleurs/copie.txt", "same");
        Scan("B");
        Scan("A");
        var rows = Database.AllFiles().Where(r => r.DiskUuid == "A").ToList();
        Database.CreateCopy(rows, Volume("B"), "", true);
        Run(Database.CopyJobs()[0]);
        Assert.Equal(1, Database.CopyJobs()[0].Skipped);
        Assert.False(File.Exists(At("B/one.txt")));
    }

    [Fact]
    public void FolderSelectionIncludesSubfolders()
    {
        Write("A/dir/sub/one.txt", "one");
        Write("A/dir/two.txt", "two");
        Write("A/dirty.txt", "three");
        Scan("A");
        var rows = Database.AllFiles();
        var roots = Tree.Build(rows);
        var folder = roots[0].Children!.Single(n => n.Name == "dir");
        var sub = folder.Children!.Single(n => n.Name == "sub");
        var visible = Tree.Visible(roots, new HashSet<string> { roots[0].Id, folder.Id, sub.Id });
        Assert.Equal(3, visible.Single(v => v.Node.Name == "one.txt").Depth);
        Assert.Single(Tree.Visible(roots, new HashSet<string>()));
        Assert.Equal(["dir/sub/one.txt", "dir/two.txt"],
            Tree.Rows([folder], rows).Select(r => r.Path).Order(StringComparer.Ordinal));
    }
}
