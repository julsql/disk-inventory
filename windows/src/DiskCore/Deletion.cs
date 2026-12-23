using static DiskCore.L10n;

namespace DiskCore;

public sealed partial class Database
{
    /// <summary>
    /// Met un dossier ou un fichier à la corbeille et le retire de l'inventaire, à condition que
    /// chacun de ses contenus ait un autre exemplaire vérifié sur un disque branché.
    /// </summary>
    /// <param name="roots">Racine de chaque disque branché, par UUID.</param>
    public void Delete(
        string uuid, string path, IReadOnlyDictionary<string, string> roots, Action<string> trash)
    {
        if (!roots.TryGetValue(uuid, out var root)) throw new DiskException(Tr("Disque non branché"));
        var target = PathResolver.Resolve(root, path);
        object?[] under = [uuid, path, path + "/", path + "/"];
        var rows = Query(
            "SELECT f.path, f.size, f.mtime, f.hash FROM files f JOIN disks d ON d.id=f.disk_id "
                + "WHERE d.uuid=? AND (f.path=? OR substr(f.path, 1, length(?))=?)",
            r => (Path: r.Text(0)!, Size: r.Long(1), Mtime: r.Real(2) ?? 0, Hash: r.Text(3)), under);
        // La racine d'un disque ne se supprime jamais.
        if (path.Length == 0 || rows.Count == 0)
            throw new DiskException(Tr("Rien à supprimer : relancez un scan du disque."));
        var changed = new DiskException(
            Tr("%@ a changé depuis le scan : relancez un scan avant de supprimer.", target));

        // Tout ce qui est réellement là doit être inventorié, à l'identique.
        var known = rows.DistinctBy(r => r.Path).ToDictionary(r => r.Path);
        var found = new List<string>();
        if (Directory.Exists(target))
        {
            var (entries, unreadable) = Walker.Walk(target);
            if (unreadable.Count > 0) throw changed;
            foreach (var entry in entries)
            {
                var inside = $"{path}/{entry.Path}";
                if (!known.TryGetValue(inside, out var row) || row.Size != entry.Size
                    || Math.Abs(row.Mtime - entry.Mtime) >= 1) throw changed;
                found.Add(inside);
            }
        }
        else
        {
            if (!known.TryGetValue(path, out var row) || !Matches(target, row.Size, row.Mtime))
                throw changed;
            found.Add(path);
        }

        var removed = Path.GetFullPath(target);
        var verified = new HashSet<string>();
        foreach (var row in found.Select(p => known[p]).Where(r => r.Size > 0))
        {
            var hash = row.Hash ?? throw changed;
            if (verified.Contains(hash)) continue;
            var others = Query(
                "SELECT d.uuid, f.path, f.size, f.mtime FROM files f JOIN disks d ON d.id=f.disk_id "
                    + "WHERE f.hash=? AND f.corrupted=0",
                r => (Uuid: r.Text(0)!, Path: r.Text(1)!, Size: r.Long(2), Mtime: r.Real(3) ?? 0), hash);
            var kept = others.Any(other =>
            {
                if (!roots.TryGetValue(other.Uuid, out var home)) return false;
                var file = PathResolver.Resolve(home, other.Path);
                var full = Path.GetFullPath(file);
                return !full.Equals(removed, StringComparison.OrdinalIgnoreCase)
                    && !full.StartsWith(removed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    && Matches(file, other.Size, other.Mtime);
            });
            if (!kept)
                throw new DiskException(Tr(
                    "Aucun autre exemplaire vérifiable de « %@ ». Branchez le disque qui le contient ou relancez un scan.",
                    row.Path));
            verified.Add(hash);
        }

        trash(target);
        Execute(
            "DELETE FROM files WHERE disk_id=(SELECT id FROM disks WHERE uuid=?) "
                + "AND (path=? OR substr(path, 1, length(?))=?)", under);
    }

    private static bool Matches(string file, long size, double mtime)
    {
        var info = new FileInfo(file);
        return info.Exists && info.Length == size
            && Math.Abs((info.LastWriteTimeUtc - DateTime.UnixEpoch).TotalSeconds - mtime) < 1;
    }
}
