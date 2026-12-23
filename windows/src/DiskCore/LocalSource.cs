using Microsoft.Win32;
using static DiskCore.L10n;

namespace DiskCore;

/// Dossier du PC inventorié comme un disque. Tous les dossiers d'un même PC sont sur le même
/// support : ils ne comptent pas comme des copies les uns des autres.
public static class LocalSource
{
    public static readonly string MachineId = ReadMachineId();

    public static string Device => $"pc:{MachineId}";

    private static string ReadMachineId()
    {
        if (OperatingSystem.IsWindows()
            && Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Cryptography", "MachineGuid", null)
                is string guid)
            return guid;
        return Environment.MachineName;
    }

    private static string Standardize(string folder) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    public static string Uuid(string folder, string? machine = null) =>
        $"local:{machine ?? MachineId}:{Standardize(folder)}";

    /// Chemin du dossier, null si l'identifiant désigne un disque.
    public static string? PathOf(string uuid)
    {
        var parts = uuid.Split(':', 3);
        return parts.Length == 3 && parts[0] == "local" ? parts[2] : null;
    }

    public static bool IsOnThisPc(string uuid) => uuid.StartsWith($"local:{MachineId}:");

    public static Volume VolumeFor(string folder, string name)
    {
        var path = Standardize(folder);
        var disk = VolumeInfo.Read(Path.GetPathRoot(path)!);
        return new Volume(
            Uuid(path), name, disk?.Filesystem ?? "", disk?.Capacity ?? 0, disk?.Free ?? 0, path);
    }

    /// Identifiant présent à cette racine : celui du volume, ou du dossier s'il existe encore.
    public static string? CurrentUuid(string root, string expecting)
    {
        if (PathOf(expecting) == null) return VolumeInfo.Read(root)?.Uuid;
        return Directory.Exists(root) ? expecting : null;
    }

    /// Refuse les dossiers qui feraient lire deux fois les mêmes fichiers, ou hors du PC.
    /// <param name="diskRoots">Racines des disques proposés au scan complet.</param>
    public static void Validate(
        string folder, IEnumerable<string> existing, IEnumerable<string> diskRoots)
    {
        var path = Standardize(folder);
        var comparison = StringComparison.OrdinalIgnoreCase;
        var separator = Path.DirectorySeparatorChar;
        bool Inside(string child, string parent) =>
            child.StartsWith(Path.TrimEndingDirectorySeparator(parent) + separator, comparison);
        var root = Path.GetPathRoot(path)!;
        if (path.Equals(Path.TrimEndingDirectorySeparator(root), comparison)
            || diskRoots.Any(r => Inside(path, r)
                || path.Equals(Path.TrimEndingDirectorySeparator(r), comparison)))
            throw new DiskException(Tr(
                "Choisissez un dossier du disque système (les autres disques se scannent en entier)."));
        foreach (var uuid in existing.Where(u => IsOnThisPc(u) && u != Uuid(path)))
        {
            if (PathOf(uuid) is { } other && (Inside(path, other) || Inside(other, path)))
                throw new DiskException(Tr("Ce dossier recoupe « %@ », déjà inventorié.", other));
        }
    }
}
