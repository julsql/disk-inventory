using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using DiskCore;
using static DiskCore.L10n;

namespace DiskInventory;

/// Accès à l'Explorateur.
internal static class Explorer
{
    public static void Open(string target) =>
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    public static void Reveal(IReadOnlyList<string> paths)
    {
        // Une fenêtre par dossier, avec tous ses éléments sélectionnés.
        foreach (var group in paths.GroupBy(p => Path.GetDirectoryName(p)))
        {
            if (group.Key == null) { Open(group.First()); continue; } // racine d'un disque
            if (SHParseDisplayName(group.Key, 0, out var folder, 0, out _) != 0) continue;
            var items = group.Select(p => SHParseDisplayName(p, 0, out var id, 0, out _) == 0 ? id : 0)
                .Where(id => id != 0).ToArray();
            _ = SHOpenFolderAndSelectItems(folder, (uint)items.Length, items, 0);
            foreach (var id in items) Marshal.FreeCoTaskMem(id);
            Marshal.FreeCoTaskMem(folder);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(
        string name, nint context, out nint id, uint attributes, out uint found);

    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(nint folder, uint count, nint[] items, uint flags);
}

internal static class RecycleBin
{
    private const uint Delete = 3;
    // Annulable, sans confirmation, sauf si Windows devait supprimer définitivement.
    private const ushort AllowUndo = 0x40, NoConfirmation = 0x10, WarnBeforeNuke = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Operation
    {
        public nint Window;
        public uint Function;
        public string From;
        public string? To;
        public ushort Flags;
        public bool Aborted;
        public nint Mappings;
        public string? Title;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref Operation operation);

    public static void Send(string path)
    {
        var operation = new Operation
        {
            Window = new WindowInteropHelper(Application.Current.MainWindow).Handle,
            Function = Delete, From = path + '\0', // liste terminée par deux zéros
            Flags = AllowUndo | NoConfirmation | WarnBeforeNuke,
        };
        var code = SHFileOperationW(ref operation);
        if (operation.Aborted) throw new DiskException(Tr("Suppression annulée."));
        if (code != 0) throw new DiskException(Tr("Impossible de supprimer %@ (erreur %@).", path, code));
    }
}

internal static class Sharing
{
    public static async Task Share(string path, string title)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        var window = new WindowInteropHelper(Application.Current.MainWindow).Handle;
        var manager = DataTransferManagerInterop.GetForWindow(window);
        void Provide(DataTransferManager sender, DataRequestedEventArgs args)
        {
            args.Request.Data.Properties.Title = title;
            args.Request.Data.SetStorageItems([file]);
            sender.DataRequested -= Provide;
        }
        manager.DataRequested += Provide;
        DataTransferManagerInterop.ShowShareUIForWindow(window);
    }
}
