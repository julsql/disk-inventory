using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using static DiskCore.L10n;

namespace DiskCore;

public sealed partial class Database
{
    public List<Disk> Disks() => Query("""
        SELECT d.id, d.uuid, d.name, d.filesystem, d.capacity, d.free, d.last_scan_at,
          d.status, d.unreadable_folders, COUNT(f.id), TOTAL(f.size), COUNT(f.error),
          TOTAL(f.corrupted)
        FROM disks d LEFT JOIN files f ON f.disk_id=d.id
        GROUP BY d.id ORDER BY d.name
        """, r => new Disk(
            r.Long(0), r.Text(1)!, r.Text(2)!, r.Text(3) ?? "", r.Long(4), r.Long(5),
            r.Real(6) is { } t ? DateTime.UnixEpoch.AddSeconds(t).ToLocalTime() : null,
            r.Text(7) ?? "", (int)r.Long(8), (int)r.Long(9), r.Long(10), (int)r.Long(11),
            (int)r.Long(12)));

    public void Forget(long disk) => Execute("DELETE FROM disks WHERE id=?", disk);

    private List<FileRow> Files(
        string note, string condition, object?[] values, string order = "d.name, f.path") =>
        Query($"""
            SELECT f.id, d.uuid, d.name, f.path, f.name, f.size, f.hash, f.mtime, {note},
              f.taken_at, f.camera, f.width, f.height, f.duration, f.codec, c.copies, c.disks
            FROM files f JOIN disks d ON d.id=f.disk_id
            LEFT JOIN (
              SELECT y.hash, COUNT(*) AS copies,
                COUNT(DISTINCT COALESCE(x.device, x.uuid)) AS disks
              FROM files y JOIN disks x ON x.id=y.disk_id
              WHERE y.hash IS NOT NULL AND y.size>0 GROUP BY y.hash) c ON c.hash=f.hash
            WHERE {condition} ORDER BY {order}
            """, ReadFile, values);

    private static FileRow ReadFile(SqliteDataReader r)
    {
        var media = new List<string>();
        if (r.Text(9) is { } taken) media.Add(taken);
        if (r.Text(10) is { } camera) media.Add(camera);
        if (r.Long(11) > 0) media.Add($"{r.Long(11)}×{r.Long(12)}");
        if (r.Real(13) is { } duration) media.Add($"{(int)duration / 60}:{(int)duration % 60:00}");
        if (r.Text(14) is { } codec) media.Add(codec);
        return new FileRow(
            r.Long(0), r.Text(1)!, r.Text(2)!, r.Text(3)!, r.Text(4)!, r.Long(5), r.Text(6) ?? "",
            DateTime.UnixEpoch.AddSeconds(r.Real(7) ?? 0), r.Text(8) ?? "",
            string.Join(" · ", media), (int)r.Long(15), (int)r.Long(16));
    }

    public List<FileRow> AllFiles() => Files("COALESCE(f.error, '')", "1", []);

    /// Les fichiers vides sont ignorés : ils ont tous le même hash.
    public List<FileRow> Compare(long first, long second, Comparison kind)
    {
        var other = kind == Comparison.OnlySecond ? first : second;
        var own = kind == Comparison.OnlySecond ? second : first;
        const string onOther = "SELECT 1 FROM files o WHERE o.disk_id=? AND o.hash=f.hash";
        const string basis = "f.disk_id=? AND f.hash IS NOT NULL AND f.size>0";
        return kind switch
        {
            Comparison.OnlyFirst or Comparison.OnlySecond =>
                Files("''", $"{basis} AND NOT EXISTS({onOther})", [own, other]),
            Comparison.Common => Files(
                "(SELECT MIN(o.path) FROM files o WHERE o.disk_id=? AND o.hash=f.hash)",
                $"{basis} AND EXISTS({onOther})", [other, own, other]),
            _ => Files(
                "?",
                $"{basis} AND EXISTS(SELECT 1 FROM files o "
                    + "WHERE o.disk_id=? AND o.path=f.path AND o.hash<>f.hash)",
                [Tr("contenu différent sur l'autre disque"), own, other]),
        };
    }

    /// Fichiers dont le contenu est présent sur moins de `minimumDisks` disques.
    public List<FileRow> UnderReplicated(long? disk, int minimumDisks)
    {
        const string count = "(SELECT COUNT(DISTINCT COALESCE(x.device, x.uuid)) "
            + "FROM files o JOIN disks x ON x.id=o.disk_id WHERE o.hash=f.hash)";
        return Files(
            "(SELECT group_concat(DISTINCT x.name) FROM files o JOIN disks x ON x.id=o.disk_id "
                + "WHERE o.hash=f.hash)",
            $"f.hash IS NOT NULL AND f.size>0 AND (? IS NULL OR f.disk_id=?) AND {count} < ?",
            [disk, disk, minimumDisks]);
    }

    /// Fichiers présents plusieurs fois sur un même disque, les plus gros d'abord.
    public List<FileRow> Duplicates(long? disk)
    {
        const string count =
            "(SELECT COUNT(*) FROM files o WHERE o.hash=f.hash AND o.disk_id=f.disk_id)";
        return Files(
            $"{count} || ' ' || ?",
            $"f.hash IS NOT NULL AND f.size>0 AND (? IS NULL OR f.disk_id=?) AND {count}>1",
            [Tr("exemplaires"), disk, disk], "f.size DESC, f.hash, d.name, f.path");
    }

    public List<FileRow> Search(string text)
    {
        var escaped = text.Normalize(NormalizationForm.FormC)
            .Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        return Files(
            "''", "f.path LIKE ? ESCAPE '\\' OR f.hash=?",
            [$"%{escaped}%", text.ToLowerInvariant()]);
    }

    /// Fichiers illisibles ou dont le contenu a changé sans modification.
    public List<FileRow> Problems() => Files(
        "CASE WHEN f.corrupted=1 THEN ? ELSE f.error END",
        "f.corrupted=1 OR f.error IS NOT NULL", [Tr("CORROMPU")]);
}

public static class Summary
{
    public static string Csv(IEnumerable<FileRow> rows)
    {
        static string Quote(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
        var lines = rows.Select(row => string.Join(";", new[]
        {
            row.DiskName, row.Path, row.Size.ToString(), row.Copies.ToString(),
            row.DiskCount.ToString(), row.Hash,
            row.Modified.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            row.Note, row.Media,
        }.Select(Quote)));
        var header = Tr("disque;chemin;taille;copies;disques;sha256;modifié;info;média");
        return string.Join("\n", lines.Prepend(header)) + "\n";
    }
}
