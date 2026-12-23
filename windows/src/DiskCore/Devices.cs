using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using static DiskCore.L10n;

namespace DiskCore;

/// Volume d'un disque externe branché mais sans lettre de lecteur.
public sealed record UnmountedVolume(string Id, string Name, long Size);

public static partial class VolumeInfo
{
    private const uint ShareAll = 3, OpenExisting = 3;
    private const uint IoctlPartitionInfo = 0x00070048;
    private const uint IoctlDeviceNumber = 0x002D1080;
    private const uint IoctlQueryProperty = 0x002D1400;

    /// Ouverture sans droit d'accès : suffisante pour interroger, sans être administrateur.
    private static SafeFileHandle Open(string volume) =>
        CreateFile($@"\\.\{volume.TrimEnd('\\').Replace(@"\\?\", "")}", 0, ShareAll, 0, OpenExisting, 0, 0);

    private static unsafe bool Control(
        SafeFileHandle handle, uint code, ReadOnlySpan<byte> input, Span<byte> output)
    {
        fixed (byte* i = input)
        fixed (byte* o = output)
            return DeviceIoControl(handle, code, i, input.Length, o, output.Length, out _, 0);
    }

    private static long PartitionLength(string volume)
    {
        using var handle = Open(volume);
        Span<byte> info = stackalloc byte[144];
        return !handle.IsInvalid && Control(handle, IoctlPartitionInfo, [], info)
            ? BitConverter.ToInt64(info[16..]) : 0;
    }

    private static uint TotalSectors(string mount) => (uint)(PartitionLength(mount) / 512);

    private static bool IsExternal(string volume)
    {
        using var handle = Open(volume);
        if (handle.IsInvalid) return false;
        Span<byte> query = stackalloc byte[12]; // StorageDeviceProperty, requête standard
        Span<byte> descriptor = stackalloc byte[64];
        if (!Control(handle, IoctlQueryProperty, query, descriptor)) return false;
        var removable = descriptor[10] != 0;
        var bus = BitConverter.ToInt32(descriptor[28..]);
        return removable || bus is 4 or 7 or 12; // FireWire, USB, carte SD
    }

    public static List<UnmountedVolume> Unmounted()
    {
        var found = new List<UnmountedVolume>();
        if (!OperatingSystem.IsWindows()) return found;
        var name = new char[261];
        var search = FindFirstVolume(name, name.Length);
        if (search == -1) return found;
        try
        {
            do
            {
                var volume = Text(name);
                var paths = new char[1024];
                if (!GetVolumePathNames(volume, paths, paths.Length, out _) || Text(paths).Length > 0
                    || !IsExternal(volume)) continue;
                // Sans système de fichiers lisible (partition EFI, APFS…), rien à monter.
                var label = new char[261];
                var filesystem = new char[261];
                if (!GetVolumeInformation(volume, label, label.Length, out _, out _, out _,
                        filesystem, filesystem.Length)) continue;
                var title = Text(label);
                if (title is "EFI" or "Recovery") continue;
                var size = PartitionLength(volume);
                found.Add(new UnmountedVolume(volume, title.Length == 0 ? Text(filesystem) : title, size));
            }
            while (FindNextVolume(search, name, name.Length));
        }
        finally { FindVolumeClose(search); }
        return found;
    }

    /// Attribue une lettre au volume ; Windows demande l'autorisation administrateur.
    [SupportedOSPlatform("windows")]
    public static void Mount(UnmountedVolume volume)
    {
        var used = DriveInfo.GetDrives().Select(d => d.Name[0]).ToHashSet();
        var letter = "DEFGHIJKLMNOPQRSTUVWXYZ".FirstOrDefault(c => !used.Contains(c));
        if (letter == default) throw new DiskException(Tr("Aucune lettre de lecteur libre."));
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "mountvol.exe"))
        {
            UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            ArgumentList = { $"{letter}:", volume.Id },
        };
        try
        {
            using var process = Process.Start(start)!;
            process.WaitForExit();
            if (process.ExitCode != 0) throw new DiskException(Tr("Ce volume ne peut pas être monté."));
        }
        catch (Win32Exception error) { throw new DiskException(error.Message); }
    }

    private static int DeviceNumber(string path)
    {
        using var handle = Open(path);
        Span<byte> number = stackalloc byte[12];
        return !handle.IsInvalid && Control(handle, IoctlDeviceNumber, [], number)
            ? BitConverter.ToInt32(number[4..]) : -1;
    }

    /// Éjection sûre du périphérique, comme « Retirer en toute sécurité ».
    [SupportedOSPlatform("windows")]
    public static unsafe void Eject(Volume volume)
    {
        var refused = new DiskException(Tr("Windows refuse l'éjection : un programme utilise le disque."));
        var target = DeviceNumber(volume.Root);
        if (target < 0) throw refused;
        var diskInterface = new Guid("53F56307-B6BF-11D0-94F2-00A0C91EFB8B");
        var set = SetupDiGetClassDevs(&diskInterface, 0, 0, 0x12); // présents, avec interface
        if (set == -1) throw refused;
        try
        {
            var data = new InterfaceData { Size = sizeof(InterfaceData) };
            for (var index = 0; SetupDiEnumDeviceInterfaces(set, 0, &diskInterface, index, &data); index++)
            {
                var device = new DeviceData { Size = sizeof(DeviceData) };
                var detail = stackalloc byte[1024];
                *(int*)detail = IntPtr.Size == 8 ? 8 : 6;
                if (!SetupDiGetDeviceInterfaceDetail(set, &data, detail, 1024, 0, &device)) continue;
                var path = new string((char*)(detail + 4));
                using var handle = CreateFile(path, 0, ShareAll, 0, OpenExisting, 0, 0);
                Span<byte> number = stackalloc byte[12];
                if (handle.IsInvalid || !Control(handle, IoctlDeviceNumber, [], number)
                    || BitConverter.ToInt32(number[4..]) != target) continue;
                // On éjecte le parent (le boîtier USB), pas seulement le disque.
                if (CM_Get_Parent(out var parent, device.DevInst, 0) != 0
                    || CM_Request_Device_Eject(parent, out var veto, 0, 0, 0) != 0 || veto != 0)
                    throw refused;
                return;
            }
            throw refused;
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InterfaceData { public int Size; public Guid Class; public int Flags; public nint Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceData { public int Size; public Guid Class; public uint DevInst; public nint Reserved; }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(
        string name, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(
        SafeFileHandle device, uint code, byte* input, int inputSize, byte* output, int outputSize,
        out int returned, nint overlapped);

    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstVolumeW")]
    private static partial nint FindFirstVolume([Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.U2)] char[] name, int size);

    [LibraryImport("kernel32.dll", EntryPoint = "FindNextVolumeW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindNextVolume(nint search, [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.U2)] char[] name, int size);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindVolumeClose(nint search);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumePathNamesForVolumeNameW",
        StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumePathNames(
        string volume, [Out] char[] paths, int size, out int length);

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW")]
    private static unsafe partial nint SetupDiGetClassDevs(Guid* guid, nint enumerator, nint window, uint flags);

    [LibraryImport("setupapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetupDiEnumDeviceInterfaces(
        nint set, nint device, Guid* guid, int index, InterfaceData* data);

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetupDiGetDeviceInterfaceDetail(
        nint set, InterfaceData* data, byte* detail, int size, nint required, DeviceData* device);

    [LibraryImport("setupapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiDestroyDeviceInfoList(nint set);

    [LibraryImport("cfgmgr32.dll")]
    private static partial int CM_Get_Parent(out uint parent, uint device, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Request_Device_EjectW")]
    private static partial int CM_Request_Device_Eject(
        uint device, out int veto, nint vetoName, int length, uint flags);
}
