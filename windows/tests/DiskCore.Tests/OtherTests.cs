using System.Text.RegularExpressions;
using DiskCore;

namespace DiskCore.Tests;

public class LocalSourceTests : Fixture
{
    private Volume Folder(string name) => LocalSource.VolumeFor(At(name), name);

    private void Scan(Volume volume) => new Scanner(Database).Scan(volume, false, _ => volume.Uuid);

    [Fact]
    public void FoldersOfOnePcAreNotCopiesOfEachOther()
    {
        Write("docs/a.txt", "same");
        Write("photos/b.txt", "same");
        Scan(Folder("docs"));
        Scan(Folder("photos"));
        Assert.Equal([1, 1], Database.AllFiles().Select(r => r.DiskCount));
        Assert.Equal(2, Database.UnderReplicated(null, 2).Count);

        Write("usb/c.txt", "same");
        Scan(Volume("usb"));
        Assert.Equal([2, 2, 2], Database.AllFiles().Select(r => r.DiskCount));
        Assert.Equal(Path.Combine(Folder("docs").Root, "a.txt"),
            Database.AllFiles().Single(r => r.Name == "a.txt").FullPath);
    }

    [Fact]
    public void OverlappingFoldersAreRefused()
    {
        string[] existing = [Folder("docs").Uuid];
        Assert.Throws<DiskException>(() => LocalSource.Validate(At("docs/sub"), existing, []));
        Assert.Throws<DiskException>(() => LocalSource.Validate(Temp, existing, []));
        Assert.Throws<DiskException>(() => LocalSource.Validate(At("x/y"), [], [At("x")]));
        LocalSource.Validate(At("docs2"), existing, []);
    }

    [Fact]
    public void StatsByTypeRedundancyAndDuplicates()
    {
        Write("A/one.jpg", "photo");
        Write("A/two.jpg", "photo");
        Write("A/notes.txt", "seul");
        Write("B/one.jpg", "photo");
        Scan(Volume("A"));
        Scan(Volume("B"));
        var stats = Stats.Compute(Database.AllFiles());
        Assert.Equal(4, stats.Total.Files);
        Assert.Equal((1, 3, 1), (stats.Unsaved.Files, stats.Twice.Files, stats.Duplicates.Files));
        Assert.Equal(["Photos", "Documents"], stats.CategoryShares.Select(s => s.Label));
        Assert.Equal(1, Stats.Compute(Database.AllFiles(), "B").Total.Files);
    }
}

public class ReleaseTests
{
    private static string Json(string url, string name = "Inventaire-1.2.0-windows-setup.exe") => $$"""
        {"tag_name": "1.2.0", "html_url": "https://github.com/o/r/releases/tag/1.2.0",
         "assets": [{"name": "Inventaire-1.2.0.zip", "browser_download_url": "https://github.com/a.zip"},
          {"name": "{{name}}", "browser_download_url": "{{url}}", "digest": "sha256:AB"}]}
        """;

    [Fact]
    public void ParsesOnlyTheWindowsInstaller()
    {
        var release = Release.Parse(Json("https://github.com/o/r/s.exe"));
        Assert.Equal(("1.2.0", "ab"), (release!.Version, release.Sha256));
        Assert.Null(Release.Parse(Json("https://example.com/s.exe")));
        Assert.Null(Release.Parse(Json("https://github.com/o/r/s.exe", "autre.zip")));
        Assert.Null(Release.Parse("pas du json"));
    }

    [Fact]
    public void ComparesVersions()
    {
        Assert.True(Release.IsNewer("1.10.0", "1.9"));
        Assert.False(Release.IsNewer("1.0.0", "1.0"));
        Assert.False(Release.IsNewer("1.0", "1.1"));
    }

    [Fact]
    public void SimplifiesNotes()
    {
        var hash = new string('a', 40);
        Assert.Equal("**Nouveautés**\n• export",
            Release.Clean($"## Nouveautés\r\n* export ({hash})\r\n<img src=\"x\">\r\n"));
    }
}

public class CrashReportTests
{
    private const string Event = """
        Application: Inventaire.exe
        CoreCLR Version: 10.0.0
        Description: The process was terminated due to an unhandled exception.
        Exception Info: System.InvalidOperationException: Cannot read C:\Users\moi\secret.txt
           at System.IO.File.Open()
           at DiskInventory.App.Boom() in C:\Users\moi\src\App.cs:line 12
        """;

    [Fact]
    public void KeepsStackWithoutMessagesOrPaths()
    {
        L10n.English = false;
        var report = CrashReport.Parse(Event, "Inventaire.exe", "1.0.0", "Windows")!;
        Assert.Equal("System.InvalidOperationException", report.Error);
        Assert.Equal("DiskInventory.App.Boom() (App.cs:12)", report.Location);
        Assert.Contains("0 System.IO.File.Open()", report.Summary);
        Assert.DoesNotContain("moi", report.Summary);
        Assert.Null(CrashReport.Parse(Event, "Autre.exe", "1.0.0", "Windows"));
    }

    [Fact]
    public void PayloadKeepsTopOfStack()
    {
        var report = new CrashReport("1", "w", "e", "", "haut " + new string('x', 4000));
        var trace = report.Payload("clic")["trace"];
        Assert.Equal(3000, trace.Length);
        Assert.StartsWith("haut", trace);
        Assert.EndsWith("Commentaire : clic", trace);
    }
}

public class VolumeTests
{
    /// Valeurs relevées avec `diskutil info` sur des images formatées par macOS.
    [Theory]
    [InlineData("exFAT", 0x6B2BAC9Au, 0u, "76AB7241-AED9-397F-A85E-FE659C7A94BB")]
    [InlineData("FAT32", 0xEB8E13F6u, 122880u, "3F32688D-CFCA-3655-BC2F-1F2947539765")]
    public void SameUuidAsMacOs(string fs, uint serial, uint sectors, string uuid) =>
        Assert.Equal(uuid, VolumeInfo.MacUuid(fs, serial, sectors));
}

/// Aucun texte ne doit rester en français sur un PC en anglais.
public class L10nTests
{
    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../.."));

    [Fact]
    public void EveryTranslatedStringExistsInEnglish()
    {
        var keys = Directory
            .EnumerateFiles(Path.Combine(Root(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), """\bTr\(\s*"((?:[^"\\]|\\.)*)" """.Trim()))
            .Select(m => m.Groups[1].Value.Replace("\\n", "\n"))
            .ToList();
        Assert.True(keys.Count > 40);
        Assert.Empty(keys.Where(k => !L10n.Table.ContainsKey(k)).Distinct());
    }

    [Fact]
    public void TitlesAndPlaceholdersMatch()
    {
        var titles = Enum.GetValues<Category>().Select(c => c.Title())
            .Concat(Enum.GetValues<CopyFilter>().Select(FileFilter.Title))
            .Concat(Enum.GetValues<CopyStatus>().Select(CopyJob.Name));
        Assert.All(titles, t => Assert.Contains(t, L10n.Table.Keys));
        Assert.All(L10n.Table, e =>
            Assert.Equal(e.Key.Split("%@").Length, e.Value.Split("%@").Length));
    }
}
