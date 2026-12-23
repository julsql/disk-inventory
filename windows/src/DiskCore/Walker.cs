using System.Text;

namespace DiskCore;

/// <param name="Path">Relatif à la racine, avec des « / », en NFC (comme l'app Mac).</param>
internal sealed record Entry(string Path, string FullPath, long Size, double Mtime, double Ctime);

public static class Exclusions
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ".DS_Store", ".Spotlight-V100", ".Trashes", ".Trash", ".fseventsd", ".TemporaryItems",
        ".DocumentRevisions-V100", ".MobileBackups", ".apdisk", ".VolumeIcon.icns",
        "Backups.backupdb", "$RECYCLE.BIN", "System Volume Information", "Thumbs.db",
        ".HFS+ Private Directory Data\r", ".journal", ".journal_info_block",
    };

    /// Fichiers temporaires d'une copie en cours.
    internal const string PartialPrefix = ".inventaire-partiel-";

    public static bool IsExcluded(string name, string path) =>
        Names.Contains(name) || name.StartsWith("._") || name.StartsWith(PartialPrefix)
        || name.EndsWith(".backupbundle")
        // Vignettes générées par Photos.
        || path.Contains(".photoslibrary/resources/derivatives");
}

internal static class Walker
{
    // Fichiers restés dans le cloud (OneDrive, iCloud) : les lire les téléchargerait.
    private const FileAttributes CloudOnly = (FileAttributes)0x400000 | FileAttributes.Offline;

    private static readonly EnumerationOptions Options =
        new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    private static double Seconds(DateTime utc) => (utc - DateTime.UnixEpoch).TotalSeconds;

    /// Lève une erreur si la racine est illisible ; les sous-dossiers illisibles sont listés.
    /// <param name="skipping">Chemins relatifs à ne pas parcourir.</param>
    public static (List<Entry> Entries, List<string> Unreadable) Walk(
        string root, IReadOnlySet<string>? skipping = null, CancellationToken token = default)
    {
        var entries = new List<Entry>();
        var unreadable = new List<string>();
        var stack = new Stack<(DirectoryInfo, string)>();
        stack.Push((new DirectoryInfo(root), ""));
        while (stack.TryPop(out var item))
        {
            var (directory, prefix) = item;
            token.ThrowIfCancellationRequested();
            List<FileSystemInfo> children;
            try { children = [.. directory.EnumerateFileSystemInfos("*", Options)]; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (prefix.Length == 0) throw;
                unreadable.Add(prefix);
                continue;
            }
            foreach (var child in children)
            {
                var name = child.Name.Normalize(NormalizationForm.FormC);
                var path = prefix.Length == 0 ? name : $"{prefix}/{name}";
                if (Exclusions.IsExcluded(name, path) || skipping?.Contains(path) == true) continue;
                try
                {
                    if (child.LinkTarget != null) continue; // liens symboliques et jonctions
                    if (child is DirectoryInfo folder) stack.Push((folder, path));
                    else if (child is FileInfo file && (file.Attributes & CloudOnly) == 0)
                        entries.Add(new Entry(
                            path, file.FullName, file.Length, Seconds(file.LastWriteTimeUtc),
                            Seconds(file.CreationTimeUtc)));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    unreadable.Add(path);
                }
            }
        }
        // Ordre par chemin : limite les déplacements de tête sur un disque mécanique.
        entries.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return (entries, unreadable);
    }
}

public static class PathResolver
{
    /// Chemin réel d'un chemin d'inventaire. NTFS ne normalise pas l'Unicode : un nom écrit en
    /// NFD (venu d'un Mac) doit être retrouvé à partir de sa forme NFC.
    public static string Resolve(string root, string relative)
    {
        var direct = relative.Length == 0
            ? root
            : Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        if (Path.Exists(direct)) return direct;
        var current = root;
        foreach (var part in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(current, part);
            if (!Path.Exists(next))
            {
                if (!Directory.Exists(current)) return direct;
                var match = Directory.EnumerateFileSystemEntries(current).FirstOrDefault(
                    e => Path.GetFileName(e).Normalize(NormalizationForm.FormC) == part);
                if (match == null) return direct;
                next = match;
            }
            current = next;
        }
        return current;
    }
}
