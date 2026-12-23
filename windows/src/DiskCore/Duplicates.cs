using System.Globalization;

namespace DiskCore;

/// <param name="Path">Chemin depuis la racine du disque (vide pour la racine).</param>
/// <param name="Matched">Nombre de fichiers du groupe présents à cet emplacement.</param>
public sealed record DuplicateLocation(string DiskUuid, string DiskName, string Path, int Matched);

/// <summary>
/// Folders : dossiers au contenu identique. Covered : dossier dont chaque fichier existe aussi
/// ailleurs, mais pas dans un dossier identique. Files : fichiers en double.
/// </summary>
public enum DuplicateKind { Folders, Covered, Files }

/// <param name="Size">Taille d'un exemplaire.</param>
/// <param name="Locations">Exemplaires identiques ; pour Covered, le dossier puis ceux des copies.</param>
public sealed record DuplicateGroup(
    string Id, DuplicateKind Kind, string Name, long Size, int Files,
    IReadOnlyList<DuplicateLocation> Locations)
{
    public long Reclaimable => Kind == DuplicateKind.Covered ? Size : Size * (Locations.Count - 1);
}

public sealed record DuplicateReport(
    List<DuplicateGroup> Folders, List<DuplicateGroup> Covered, List<DuplicateGroup> Files)
{
    public static DuplicateReport Empty => new([], [], []);
}

public static class Duplicates
{
    private sealed class Folder(string path, string name, int disk)
    {
        public readonly string Path = path, Name = name;
        public readonly int Disk = disk;
        public readonly Dictionary<string, Folder> Folders = new(StringComparer.Ordinal);
        public readonly List<int> Direct = [];
        /// Fichiers non vides du sous-arbre.
        public readonly List<int> All = [];
        public long Size;
        /// Somme des hashs : indépendante de l'ordre et des noms.
        public ulong First, Second;
        /// Faux si un fichier illisible empêche de comparer le contenu.
        public bool Complete = true;

        public IEnumerable<Folder> Children => Folders.Values.OrderBy(f => f.Path, StringComparer.Ordinal);

        public bool Contains(string other) =>
            Path.Length == 0 || other == Path || other.StartsWith(Path + "/", StringComparison.Ordinal);
    }

    private static ulong Half(string hash, int start) =>
        hash.Length >= start + 16
        && ulong.TryParse(hash.AsSpan(start, 16), NumberStyles.HexNumber, null, out var value)
            ? value : 0;

    /// <param name="sameDisk">Ne compte que les exemplaires présents sur un même disque.</param>
    public static DuplicateReport Find(IReadOnlyList<FileRow> rows, bool sameDisk)
    {
        var disks = new List<(string Uuid, string Name)>();
        var roots = new Dictionary<string, Folder>();
        var diskOf = new int[rows.Count];
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (!roots.TryGetValue(row.DiskUuid, out var folder))
            {
                folder = roots[row.DiskUuid] = new Folder("", row.DiskName, disks.Count);
                disks.Add((row.DiskUuid, row.DiskName));
            }
            diskOf[index] = folder.Disk;
            var parts = row.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts.SkipLast(1))
            {
                if (!folder.Folders.TryGetValue(part, out var next))
                {
                    var path = folder.Path.Length == 0 ? part : $"{folder.Path}/{part}";
                    next = folder.Folders[part] = new Folder(path, part, folder.Disk);
                }
                folder = next;
            }
            folder.Direct.Add(index);
        }

        var contents = new Dictionary<(int Disk, string Hash), List<int>>();
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (row.Size <= 0 || row.Hash.Length == 0) continue;
            var key = (sameDisk ? diskOf[index] : 0, row.Hash);
            if (!contents.TryGetValue(key, out var list)) list = contents[key] = [];
            list.Add(index);
        }

        var candidates = new Dictionary<(int, int, long, ulong, ulong), List<Folder>>();
        void Measure(Folder folder)
        {
            foreach (var child in folder.Children)
            {
                Measure(child);
                folder.All.AddRange(child.All);
                folder.Size += child.Size;
                folder.First += child.First;
                folder.Second += child.Second;
                folder.Complete &= child.Complete;
            }
            foreach (var index in folder.Direct)
            {
                if (rows[index].Size <= 0) continue;
                var hash = rows[index].Hash;
                if (hash.Length == 0)
                {
                    folder.Complete = false;
                    continue;
                }
                folder.All.Add(index);
                folder.Size += rows[index].Size;
                folder.First += Half(hash, 0);
                folder.Second += Half(hash, 16);
            }
            if (!folder.Complete || folder.All.Count < 2) return;
            var signature = (sameDisk ? folder.Disk : 0, folder.All.Count, folder.Size, folder.First,
                folder.Second);
            if (!candidates.TryGetValue(signature, out var group)) group = candidates[signature] = [];
            group.Add(folder);
        }
        var sorted = roots.Values.OrderBy(f => f.Disk).ToList();
        sorted.ForEach(Measure);

        DuplicateLocation Location(Folder folder, int matched) =>
            new(disks[folder.Disk].Uuid, disks[folder.Disk].Name, folder.Path, matched);

        // Des plus gros aux plus petits : un groupe déjà expliqué par ses parents est ignoré.
        var report = DuplicateReport.Empty;
        var twins = new Dictionary<int, List<Folder>>();
        bool Inside(string path, int disk) =>
            twins.TryGetValue(disk, out var found) && found.Any(f => f.Contains(path));

        var ordered = candidates.Values
            // Un dossier qui ne contient qu'un sous-dossier a la même signature : on garde le parent.
            .Select(group => group
                .Where(folder => !group.Any(o => o != folder && o.Disk == folder.Disk && o.Contains(folder.Path)))
                .OrderBy(f => f.Disk).ThenBy(f => f.Path, StringComparer.Ordinal).ToList())
            .Where(group => group.Count > 1)
            .OrderByDescending(g => g[0].Size).ThenByDescending(g => g[0].All.Count)
            .ThenBy(g => g[0].Disk).ThenBy(g => g[0].Path, StringComparer.Ordinal);
        foreach (var group in ordered)
        {
            if (group.All(f => Inside(f.Path, f.Disk))) continue;
            var first = group[0];
            report.Folders.Add(new DuplicateGroup(
                $"d{first.Disk}/{first.Path}", DuplicateKind.Folders,
                first.Path.Length == 0 ? disks[first.Disk].Name : first.Name, first.Size, first.All.Count,
                [.. group.Select(f => Location(f, f.All.Count))]));
            foreach (var folder in group)
            {
                if (!twins.TryGetValue(folder.Disk, out var list)) list = twins[folder.Disk] = [];
                list.Add(folder);
            }
        }

        // Dossiers contenant les copies, ou null si un fichier n'en a aucune hors du dossier.
        List<DuplicateLocation>? CopiesOf(Folder folder)
        {
            var places = new Dictionary<(int Disk, string Path), HashSet<string>>();
            foreach (var index in folder.All)
            {
                var hash = rows[index].Hash;
                var found = false;
                foreach (var other in contents[(sameDisk ? folder.Disk : 0, hash)])
                {
                    var path = rows[other].Path;
                    if (diskOf[other] == folder.Disk && folder.Contains(path)) continue;
                    found = true;
                    var slash = path.LastIndexOf('/');
                    var key = (diskOf[other], slash < 0 ? "" : path[..slash]);
                    if (!places.TryGetValue(key, out var hashes)) hashes = places[key] = [];
                    hashes.Add(hash);
                }
                if (!found) return null;
            }
            return [.. places
                .Select(p => new DuplicateLocation(
                    disks[p.Key.Disk].Uuid, disks[p.Key.Disk].Name, p.Key.Path, p.Value.Count))
                .OrderByDescending(l => l.Matched).ThenBy(l => l.DiskName, StringComparer.Ordinal)
                .ThenBy(l => l.Path, StringComparer.Ordinal)];
        }

        void Cover(Folder folder)
        {
            if (twins.TryGetValue(folder.Disk, out var list) && list.Contains(folder)) return;
            if (folder.Path.Length > 0 && folder.Complete && folder.All.Count > 1
                && CopiesOf(folder) is { } found)
            {
                report.Covered.Add(new DuplicateGroup(
                    $"c{folder.Disk}/{folder.Path}", DuplicateKind.Covered, folder.Name, folder.Size,
                    folder.All.Count, [Location(folder, folder.All.Count), .. found]));
                return;
            }
            foreach (var child in folder.Children) Cover(child);
        }
        sorted.ForEach(Cover);
        report.Covered.Sort((a, b) => b.Size != a.Size
            ? b.Size.CompareTo(a.Size) : string.CompareOrdinal(a.Id, b.Id));

        foreach (var (key, indices) in contents)
        {
            if (indices.Count < 2 || indices.All(i => Inside(rows[i].Path, diskOf[i]))) continue;
            var places = indices
                .Select(i => new DuplicateLocation(rows[i].DiskUuid, rows[i].DiskName, rows[i].Path, 1))
                .OrderBy(l => l.DiskName, StringComparer.Ordinal).ThenBy(l => l.Path, StringComparer.Ordinal);
            report.Files.Add(new DuplicateGroup(
                $"f{key.Disk}/{key.Hash}", DuplicateKind.Files, rows[indices[0]].Name,
                rows[indices[0]].Size, 1, [.. places]));
        }
        report.Files.Sort((a, b) => b.Reclaimable != a.Reclaimable
            ? b.Reclaimable.CompareTo(a.Reclaimable) : string.CompareOrdinal(a.Id, b.Id));
        return report;
    }
}
