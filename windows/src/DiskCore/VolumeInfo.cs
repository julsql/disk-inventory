using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using static DiskCore.L10n;

namespace DiskCore;

/// Identité et liste des volumes branchés.
public static partial class VolumeInfo
{
    /// UUID que macOS donne au même volume FAT ou exFAT (UUID v3 du numéro de série), pour
    /// qu'un disque scanné sur Mac puis sur PC reste un seul disque. null pour les autres formats.
    public static string? MacUuid(string filesystem, uint serial, uint totalSectors)
    {
        byte[] data = filesystem.ToUpperInvariant() switch
        {
            "EXFAT" => BitConverter.GetBytes(serial),
            "FAT32" or "FAT" when totalSectors > 0 =>
                [.. BitConverter.GetBytes(serial), .. BitConverter.GetBytes(totalSectors)],
            _ => [],
        };
        if (data.Length == 0) return null;
        byte[] space = Convert.FromHexString("B3E20F39F29211D697A400306543ECAC");
        var hash = MD5.HashData([.. space, .. data]);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        var hex = Convert.ToHexString(hash);
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }

    public static Volume? Read(string root)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var mount = Path.EndsInDirectorySeparator(root) ? root : root + "\\";
        var label = new char[261];
        var filesystem = new char[261];
        if (!GetVolumeInformation(mount, label, label.Length, out var serial, out _, out _,
                filesystem, filesystem.Length)) return null;
        var fs = Text(filesystem);
        var uuid = MacUuid(fs, serial, TotalSectors(mount)) ?? $"win:{fs}:{serial:X8}";
        var name = Text(label);
        if (name.Length == 0) name = Tr("Disque (%@)", mount.TrimEnd('\\'));
        long capacity = 0, free = 0;
        if (GetDiskFreeSpaceEx(mount, out var available, out var total, out _))
            (capacity, free) = ((long)total, (long)available);
        return new Volume(uuid, name, fs, capacity, free, mount);
    }

    private static string Text(char[] buffer) => new string(buffer).Split('\0')[0];

    /// Disques et partages branchés, hors disque système.
    public static List<Volume> Mounted()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var system = Path.GetPathRoot(Environment.SystemDirectory);
        var volumes = new List<Volume>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is not (DriveType.Removable or DriveType.Fixed or DriveType.Network)
                || drive.Name.Equals(system, StringComparison.OrdinalIgnoreCase)) continue;
            if (drive.IsReady && Read(drive.Name) is { } volume) volumes.Add(volume);
        }
        return [.. volumes.OrderBy(v => v.Name, StringComparer.CurrentCulture)];
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationW",
        StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformation(
        string root, [Out] char[] label, int labelSize, out uint serial, out uint componentLength,
        out uint flags, [Out] char[] filesystem, int filesystemSize);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW",
        StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceEx(
        string directory, out ulong available, out ulong total, out ulong free);
}
