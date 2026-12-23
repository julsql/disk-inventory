using static DiskCore.L10n;

namespace DiskCore;

public sealed class Share(string label)
{
    public string Label { get; } = label;
    public int Files { get; private set; }
    public long Size { get; private set; }

    internal void Add(FileRow row)
    {
        Files++;
        Size += row.Size;
    }
}

public sealed record DiskShare(string Id, Share Total, Share Unsaved);

public sealed class Stats
{
    public Share Total { get; } = new(Tr("Total"));
    public List<Share> CategoryShares { get; private set; } = [];
    public List<Share> Formats { get; private set; } = [];
    public Share Unsaved { get; } = new(Tr("Sur un seul disque"));
    public Share Twice { get; } = new(Tr("Sur 2 disques"));
    public Share More { get; } = new(Tr("Sur 3 disques ou plus"));
    /// Fichiers vides ou illisibles : impossible de dire s'ils sont copiés.
    public Share Unknown { get; } = new(Tr("Vides ou illisibles"));
    /// Exemplaires en trop sur un même disque.
    public Share Duplicates { get; } = new(Tr("Doublons"));
    public List<DiskShare> Disks { get; private set; } = [];

    /// <param name="disk">Limite les chiffres à un disque ; la redondance reste globale.</param>
    public static Stats Compute(IEnumerable<FileRow> rows, string? disk = null)
    {
        var stats = new Stats();
        var categories = new Dictionary<Category, Share>();
        var formats = new Dictionary<string, Share>();
        var disks = new Dictionary<string, DiskShare>();
        var seen = new HashSet<(string, string)>();
        foreach (var row in rows.Where(r => disk == null || r.DiskUuid == disk))
        {
            stats.Total.Add(row);
            var category = Categories.Of(row.Name);
            if (!categories.TryGetValue(category, out var share))
                categories[category] = share = new Share(Tr(category.Title()));
            share.Add(row);
            var format = TypeFilter.FormatOf(row.Name);
            if (!formats.TryGetValue(format, out share))
                formats[format] = share = new Share(format.Length == 0 ? Tr("sans extension") : format);
            share.Add(row);
            if (!disks.TryGetValue(row.DiskUuid, out var diskShare))
                disks[row.DiskUuid] = diskShare =
                    new DiskShare(row.DiskUuid, new Share(row.DiskName), new Share(row.DiskName));
            diskShare.Total.Add(row);
            switch (row.DiskCount)
            {
                case 0: stats.Unknown.Add(row); break;
                case 1:
                    stats.Unsaved.Add(row);
                    diskShare.Unsaved.Add(row);
                    break;
                case 2: stats.Twice.Add(row); break;
                default: stats.More.Add(row); break;
            }
            if (row.DiskCount > 0 && !seen.Add((row.DiskUuid, row.Hash))) stats.Duplicates.Add(row);
        }
        static IEnumerable<Share> Largest(IEnumerable<Share> shares) =>
            shares.OrderByDescending(s => s.Size).ThenBy(s => s.Label, StringComparer.Ordinal);
        stats.CategoryShares = [.. Largest(categories.Values)];
        stats.Formats = [.. Largest(formats.Values).Take(10)];
        stats.Disks = [.. disks.Values.OrderBy(d => d.Total.Label, StringComparer.Ordinal)];
        return stats;
    }
}
