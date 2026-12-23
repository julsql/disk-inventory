using static DiskCore.L10n;

namespace DiskCore;

public sealed record ImportReport(List<string> Added, List<string> Updated, List<string> Skipped);

public sealed partial class Database
{
    public const string ExportExtension = "inventaire";

    /// Copie cohérente de la base en un seul fichier, même pendant un scan.
    public void Export(string path)
    {
        File.Delete(path);
        Execute("VACUUM INTO ?", path);
    }

    /// Fusionne un inventaire exporté. Un disque déjà connu n'est remplacé que par un scan plus
    /// récent, et un scan complet n'est jamais écrasé par un scan partiel.
    /// <param name="busy">UUID des disques en cours de scan, à ne pas toucher.</param>
    public ImportReport Import(string path, IReadOnlySet<string>? busy = null)
    {
        // ATTACH créerait un fichier vide si la source n'existait pas.
        if (!File.Exists(path)) throw new DiskException(Tr("Base de données : %@", Tr("fichier introuvable")));
        Execute("ATTACH DATABASE ? AS source", path);
        try
        {
            var report = new ImportReport([], [], []);
            // Un export d'une ancienne version n'a pas la colonne `device`.
            var device = Query("PRAGMA source.table_info(disks)", r => r.Text(1)).Contains("device")
                ? "device" : "NULL";
            Transaction(() =>
            {
                var disks = Query(
                    "SELECT id, uuid, name, last_scan_at, status FROM source.disks ORDER BY name",
                    r => (Id: r.Long(0), Uuid: r.Text(1) ?? "", Name: r.Text(2) ?? "",
                          Date: r.Real(3) ?? 0, Complete: r.Text(4) == "complet"));
                foreach (var disk in disks)
                {
                    var local = Query(
                        "SELECT last_scan_at, status FROM main.disks WHERE uuid=?",
                        r => (Date: r.Real(0) ?? 0, Complete: r.Text(1) == "complet"), disk.Uuid);
                    if (local.Count > 0)
                    {
                        var newer = disk.Date > local[0].Date && (disk.Complete || !local[0].Complete);
                        if (!newer || busy?.Contains(disk.Uuid) == true)
                        {
                            report.Skipped.Add(disk.Name);
                            continue;
                        }
                        Execute("DELETE FROM main.disks WHERE uuid=?", disk.Uuid);
                        report.Updated.Add(disk.Name);
                    }
                    else report.Added.Add(disk.Name);

                    const string columns = "uuid, name, filesystem, capacity, free, last_scan_at, "
                        + "status, scan_seq, unreadable_folders";
                    Execute($"INSERT INTO main.disks({columns}, device) "
                        + $"SELECT {columns}, {device} FROM source.disks WHERE id=?", disk.Id);
                    const string fileColumns = "path, name, ext, size, mtime, ctime, hash, "
                        + "hashed_at, error, corrupted, taken_at, camera, width, height, latitude, "
                        + "longitude, duration, codec, scan_seq";
                    Execute($"INSERT INTO main.files(disk_id, {fileColumns}) "
                        + $"SELECT (SELECT id FROM main.disks WHERE uuid=?), {fileColumns} "
                        + "FROM source.files WHERE disk_id=?", disk.Uuid, disk.Id);
                }
            });
            return report;
        }
        finally
        {
            try { Execute("DETACH DATABASE source"); } catch (DiskException) { }
        }
    }
}
