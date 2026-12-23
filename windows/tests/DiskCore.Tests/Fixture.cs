using DiskCore;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DiskCore.Tests;

public abstract class Fixture : IDisposable
{
    protected readonly string Temp =
        Path.Combine(Path.GetTempPath(), $"diskinv-{Guid.NewGuid():N}");
    protected readonly Database Database;

    protected Fixture()
    {
        L10n.English = false;
        Directory.CreateDirectory(Temp);
        Database = new Database(Path.Combine(Temp, "db.sqlite"));
    }

    public void Dispose()
    {
        Database.Dispose();
        Directory.Delete(Temp, true);
        GC.SuppressFinalize(this);
    }

    protected string At(string path) =>
        Path.Combine(Temp, path.Replace('/', Path.DirectorySeparatorChar));

    protected void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        File.WriteAllText(At(path), content);
    }

    protected Volume Volume(string name) => new(name, name, "test", 100, 50, At(name));

    protected ScanReport Scan(string name, bool verify = false) =>
        new Scanner(Database).Scan(Volume(name), verify, _ => name);

    protected long Id(string name) => Database.Disks().Single(d => d.Name == name).Id;
}
