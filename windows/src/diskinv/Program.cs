using DiskCore;

var paths = args.Skip(1).Where(a => a != "--verify").ToList();
if (args.FirstOrDefault() != "scan" || paths.Count == 0)
{
    Console.WriteLine("Usage : diskinv scan [--verify] E:\\ [...]");
    return 1;
}

foreach (var path in paths)
{
    var root = path.TrimEnd('\\') + "\\";
    var volume = VolumeInfo.Mounted()
        .FirstOrDefault(v => v.Root.Equals(root, StringComparison.OrdinalIgnoreCase));
    if (volume == null)
    {
        Console.WriteLine($"Volume introuvable : {path}");
        return 1;
    }
    Console.WriteLine($"Scan de {volume.Name}…");
    using var database = new Database();
    var report = new Scanner(database).Scan(volume, args.Contains("--verify"), progress: progress =>
    {
        if (progress.Listing) return;
        var percent = progress.TotalBytes > 0 ? (double)progress.DoneBytes / progress.TotalBytes : 1;
        Console.Write($"\r{progress.DoneFiles}/{progress.TotalFiles} fichiers, {percent:P1}");
    });
    Console.WriteLine($"\n{report.Files} fichiers, {report.Hashed} lus, {report.Errors} erreurs, "
        + $"{report.Corrupted} corrompus, {report.Removed} disparus, "
        + $"{report.UnreadableFolders} dossiers illisibles");
}
return 0;
