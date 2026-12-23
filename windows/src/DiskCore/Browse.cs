using System.Globalization;
using System.Text;
using static DiskCore.L10n;

namespace DiskCore;

public enum Category { All, Photos, Videos, Audio, Documents, Other }

public static class Categories
{
    private static readonly HashSet<string> Videos =
        ["mov", "mp4", "m4v", "avi", "mkv", "3gp", "mts", "m2ts", "wmv", "mpg", "mpeg"];
    private static readonly HashSet<string> Audio =
        ["mp3", "m4a", "wav", "aac", "aiff", "flac", "ogg", "wma"];
    private static readonly HashSet<string> Documents =
    [
        "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "rtf", "odt", "ods", "pages",
        "numbers", "key", "csv", "md",
    ];

    public static string Title(this Category category) => category switch
    {
        Category.All => "Tous les types",
        Category.Photos => "Photos",
        Category.Videos => "Vidéos",
        Category.Audio => "Audio",
        Category.Documents => "Documents",
        _ => "Autres",
    };

    public static Category Of(string name)
    {
        var ext = TypeFilter.FormatOf(name);
        if (MediaMetadata.Images.Contains(ext)) return Category.Photos;
        if (Videos.Contains(ext)) return Category.Videos;
        if (Audio.Contains(ext)) return Category.Audio;
        return Documents.Contains(ext) ? Category.Documents : Category.Other;
    }
}

public enum CopyFilter { All, None, Two, Many }

public sealed record FileFilter(string Text = "", string? DiskUuid = null, CopyFilter Copies = CopyFilter.All)
{
    public static string Title(CopyFilter copies) => copies switch
    {
        CopyFilter.All => "Toutes les copies",
        CopyFilter.None => "Aucune copie",
        CopyFilter.Two => "Sur 2 disques",
        _ => "Sur 3 disques ou plus",
    };

    public List<FileRow> Apply(IEnumerable<FileRow> rows)
    {
        var needle = Text.Normalize(NormalizationForm.FormC);
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        return rows.Where(row =>
            (DiskUuid == null || row.DiskUuid == DiskUuid)
            && Copies switch
            {
                CopyFilter.None => row.DiskCount == 1,
                CopyFilter.Two => row.DiskCount == 2,
                CopyFilter.Many => row.DiskCount >= 3,
                _ => true,
            }
            && (needle.Length == 0 || compare.IndexOf(
                row.Path, needle, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0))
            .ToList();
    }
}

/// <param name="Format">Extension en minuscules (`""` : sans extension), null pour toutes.</param>
public sealed record TypeFilter(Category Category = Category.All, string? Format = null)
{
    public static string FormatOf(string name)
    {
        var file = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        var dot = file.LastIndexOf('.');
        // Un fichier « .caché » n'a pas d'extension.
        return dot > 0 ? file[(dot + 1)..].ToLowerInvariant() : "";
    }

    public List<FileRow> Apply(IReadOnlyList<FileRow> rows) =>
        Category == Category.All && Format == null
            ? [.. rows]
            : rows.Where(row => (Category == Category.All || Categories.Of(row.Name) == Category)
                && (Format == null || FormatOf(row.Name) == Format)).ToList();

    /// Formats présents dans la catégorie choisie, les plus fréquents d'abord.
    public List<(string Name, int Count)> Formats(IEnumerable<FileRow> rows) =>
        rows.Where(row => Category == Category.All || Categories.Of(row.Name) == Category)
            .GroupBy(row => FormatOf(row.Name))
            .Select(group => (Name: group.Key, Count: group.Count()))
            .OrderByDescending(f => f.Count).ThenBy(f => f.Name, StringComparer.Ordinal)
            .ToList();
}

/// Nœud de l'arborescence disque > dossiers > fichiers, avec les totaux du sous-arbre.
public sealed class Node
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Path { get; init; } = "";
    public string DiskUuid { get; init; } = "";
    /// Chemin depuis la racine du disque (vide pour la racine).
    public string RelativePath { get; init; } = "";
    public int Files { get; set; }
    public long Size { get; set; }
    /// Fichiers présents sur un seul disque : un doublon sur le même disque ne protège pas.
    public int Alone { get; set; }
    public int MinDisks { get; set; } = int.MaxValue;
    public int MaxDisks { get; set; }
    public long? FileId { get; init; }
    public List<Node>? Children { get; set; }

    public string Status
    {
        get
        {
            if (MaxDisks == 0) return "—";
            if (Alone == Files) return Tr("Aucune copie");
            if (Alone > 0) return Tr("%@ sur %@ sans copie", Alone, Files);
            if (FileId != null) return Tr("Sur %@ disques", MaxDisks);
            var range = MinDisks == MaxDisks ? $"{MaxDisks}" : Tr("%@ à %@", MinDisks, MaxDisks);
            return Tr("Tout est copié (%@ disques)", range);
        }
    }
}

/// Ligne affichée de l'arborescence, avec sa profondeur.
public sealed record VisibleNode(Node Node, int Depth);

public static class Tree
{
    /// Lignes à afficher : les racines, puis le contenu des dossiers dépliés, à toute profondeur.
    public static IEnumerable<VisibleNode> Visible(
        IEnumerable<Node> nodes, IReadOnlySet<string> expanded, int depth = 0) =>
        nodes.SelectMany(node => expanded.Contains(node.Id)
            ? Visible(node.Children ?? [], expanded, depth + 1).Prepend(new VisibleNode(node, depth))
            : [new VisibleNode(node, depth)]);

    private sealed class Builder
    {
        public readonly Dictionary<string, Builder> Folders = new(StringComparer.Ordinal);
        public readonly List<FileRow> Rows = [];

        public Node ToNode(string id, string name, string uuid, string diskName, string relative)
        {
            var children = Folders.Select(f => f.Value.ToNode(
                $"{id}/{f.Key}", f.Key, uuid, diskName,
                relative.Length == 0 ? f.Key : $"{relative}/{f.Key}")).ToList();
            children.AddRange(Rows.Select(row => new Node
            {
                Id = $"{id}#{row.Id}", Name = row.Name, Path = row.FullPath, DiskUuid = uuid,
                RelativePath = row.Path, Files = 1, Size = row.Size,
                Alone = row.DiskCount == 1 ? 1 : 0,
                MinDisks = row.DiskCount == 0 ? int.MaxValue : row.DiskCount,
                MaxDisks = row.DiskCount, FileId = row.Id,
            }));
            return new Node
            {
                Id = id, Name = name, DiskUuid = uuid, RelativePath = relative,
                Path = Mounts.FullPath(uuid, diskName, relative),
                Files = children.Sum(c => c.Files),
                Size = children.Sum(c => c.Size),
                Alone = children.Sum(c => c.Alone),
                MinDisks = children.Count == 0 ? int.MaxValue : children.Min(c => c.MinDisks),
                MaxDisks = children.Count == 0 ? 0 : children.Max(c => c.MaxDisks),
                Children = [.. children.OrderByDescending(c => c.Size)
                    .ThenBy(c => c.Name, StringComparer.Ordinal)],
            };
        }
    }

    /// Nœuds sélectionnés, dans l'ordre de l'arborescence.
    public static List<Node> Selected(IReadOnlySet<string> ids, IEnumerable<Node> nodes)
    {
        if (ids.Count == 0) return [];
        return nodes.SelectMany(node => (ids.Contains(node.Id) ? new[] { node } : [])
            .Concat(Selected(ids, node.Children ?? []))).ToList();
    }

    /// Fichiers contenus dans les nœuds choisis (dossiers entiers compris), sans doublon.
    public static List<FileRow> Rows(IReadOnlyList<Node> nodes, IEnumerable<FileRow> rows) =>
        rows.Where(row => nodes.Any(node => node.DiskUuid == row.DiskUuid
            && (node.RelativePath.Length == 0 || row.Path == node.RelativePath
                || row.Path.StartsWith(node.RelativePath + "/", StringComparison.Ordinal))))
            .ToList();

    public static List<Node> Build(IEnumerable<FileRow> rows)
    {
        var disks = new Dictionary<string, (string Name, Builder Root)>();
        foreach (var row in rows)
        {
            if (!disks.TryGetValue(row.DiskUuid, out var disk))
                disks[row.DiskUuid] = disk = (row.DiskName, new Builder());
            var folder = disk.Root;
            var parts = row.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts.AsSpan(0, parts.Length - 1))
            {
                if (!folder.Folders.TryGetValue(part, out var next))
                    folder.Folders[part] = next = new Builder();
                folder = next;
            }
            folder.Rows.Add(row);
        }
        return [.. disks
            .Select(d => d.Value.Root.ToNode(d.Key, d.Value.Name, d.Key, d.Value.Name, ""))
            .OrderBy(n => n.Name, StringComparer.Ordinal)];
    }
}
