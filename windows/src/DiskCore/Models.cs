namespace DiskCore;

public sealed record Volume(
    string Uuid, string Name, string Filesystem, long Capacity, long Free, string Root);

public sealed record Disk(
    long Id, string Uuid, string Name, string Filesystem, long Capacity, long Free,
    DateTime? LastScan, string Status, int UnreadableFolders, int Files, long Size, int Errors,
    int Corrupted);

/// <param name="Note">Dépend du rapport : chemin sur l'autre disque, liste des disques, erreur…</param>
/// <param name="Copies">Exemplaires de ce contenu, tous disques confondus (0 : vide ou illisible).</param>
/// <param name="DiskCount">Nombre de disques différents qui ont ce contenu.</param>
public sealed record FileRow(
    long Id, string DiskUuid, string DiskName, string Path, string Name, long Size, string Hash,
    DateTime Modified, string Note, string Media, int Copies, int DiskCount)
{
    /// Chemin absolu quand le disque est branché, sinon « Nom du disque\chemin ».
    public string FullPath => Mounts.FullPath(DiskUuid, DiskName, Path);
}

/// Racine des disques actuellement branchés (la lettre de lecteur change d'un PC à l'autre).
public static class Mounts
{
    private static IReadOnlyDictionary<string, string> _roots = new Dictionary<string, string>();

    public static void Update(IEnumerable<Volume> volumes) =>
        _roots = volumes.DistinctBy(v => v.Uuid).ToDictionary(v => v.Uuid, v => v.Root);

    public static string Root(string uuid, string diskName) =>
        LocalSource.PathOf(uuid) ?? _roots.GetValueOrDefault(uuid) ?? diskName;

    public static string FullPath(string uuid, string diskName, string relative)
    {
        var root = Root(uuid, diskName);
        return relative.Length == 0
            ? root
            : System.IO.Path.Combine(root, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
    }
}

public enum Comparison { OnlyFirst, OnlySecond, Common, Conflicts }

/// Erreur au message déjà traduit, affichable tel quel.
public class DiskException(string message) : Exception(message);
