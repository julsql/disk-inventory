using System.Windows;
using System.Windows.Controls;
using DiskCore;
using static DiskCore.L10n;

namespace DiskInventory;

public sealed class DisksView : ModelView
{
    private readonly StackPanel _cards = new() { Margin = new Thickness(16) };
    /// Mises à jour de l'avancement, sans reconstruire les cartes (les boutons restent cliquables).
    private readonly List<Action> _progress = [];
    private readonly Button _export, _share, _scanAll;
    private readonly CheckBox _verify = new()
    {
        Content = Tr("Vérification complète"), Margin = new Thickness(10, 0, 10, 0),
        ToolTip = Tr("Relit tous les fichiers, même inchangés, pour détecter la corruption"),
    };

    public DisksView(AppModel model) : base(model)
    {
        _export = Ui.Button(Tr("Exporter"), model.ExportInventory, "\uEDE1", Tr("Exporter l'inventaire dans un fichier"));
        _share = Ui.Button(Tr("Partager"), model.ShareInventory, "\uE72D",
            Tr("Partager l'inventaire (à proximité, mail…)"));
        _scanAll = Ui.Button(Tr("Tout scanner"), () =>
        {
            foreach (var volume in model.Volumes) model.Scan(volume, _verify.IsChecked == true);
        });
        var toolbar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        foreach (var item in new UIElement[]
        {
            Ui.Button(Tr("Importer"), model.ChooseInventory, "\uE8B5", Tr("Importer un inventaire")),
            _export, _share, _verify, _scanAll,
            Ui.Button(Tr("Actualiser"), model.Refresh, "\uE72C", Tr("Actualiser la liste des disques")),
        }) toolbar.Children.Add(item);
        Content = Ui.Fill(toolbar, new ScrollViewer { Content = _cards });
    }

    private void Title2(string text)
    {
        var title = Ui.Text(text, 18, bold: true);
        title.Margin = new Thickness(0, 8, 0, 8);
        _cards.Children.Add(title);
    }

    protected override void OnChanged()
    {
        _cards.Children.Clear();
        _progress.Clear();
        _export.IsEnabled = _share.IsEnabled = Model.Disks.Count > 0;
        _scanAll.IsEnabled = Model.Volumes.Count > 0;

        Title2(Tr("Branchés"));
        if (Model.Volumes.Count == 0) _cards.Children.Add(Ui.Text(Tr("Aucun disque externe détecté.")));
        foreach (var volume in Model.Volumes)
            Card(volume.Name, volume.Capacity, volume.Free, Disk(volume.Uuid), volume);
        foreach (var volume in Model.Unmounted)
        {
            var mount = Ui.Button(Tr("Monter"), () => Model.Mount(volume));
            mount.IsEnabled = !Model.Mounting.Contains(volume.Id);
            var info = Ui.Text(Tr("Non monté · %@", Size(volume.Size)), secondary: true);
            info.Margin = new Thickness(10, 0, 0, 0);
            _cards.Children.Add(Ui.Card(Ui.Split(Ui.Row(Ui.Text(volume.Name, bold: true), info), mount)));
        }
        Title2(Tr("Sur ce PC"));
        foreach (var folder in Model.Folders)
            Card(folder.Name, folder.Capacity, folder.Free, Disk(folder.Uuid), folder);
        var choose = Ui.Button(Tr("Scanner un dossier de ce PC…"), Model.ChooseFolder);
        choose.HorizontalAlignment = HorizontalAlignment.Left;
        _cards.Children.Add(choose);
        var offline = Model.Disks
            .Where(d => !Model.Volumes.Concat(Model.Folders).Any(v => v.Uuid == d.Uuid)).ToList();
        if (offline.Count > 0) Title2(Tr("Non branchés (déjà inventoriés)"));
        foreach (var disk in offline) Card(disk.Name, disk.Capacity, disk.Free, disk, null);
    }

    private Disk? Disk(string uuid) => Model.Disks.FirstOrDefault(d => d.Uuid == uuid);

    private void Card(string name, long capacity, long free, Disk? disk, Volume? volume)
    {
        var buttons = new List<UIElement>();
        if (volume != null)
        {
            if (Model.IsScanning(volume.Uuid))
                buttons.Add(Ui.Button(Tr("Arrêter"), () => Model.Cancel(volume.Uuid)));
            else
            {
                var scan = Ui.Button(Tr("Scanner"), () => Model.Scan(volume, _verify.IsChecked == true));
                scan.IsEnabled = !Model.Ejecting.Contains(volume.Uuid);
                buttons.Add(scan);
            }
            if (LocalSource.PathOf(volume.Uuid) == null)
            {
                var busy = Model.IsInUse(volume.Uuid);
                var eject = Ui.Button(Tr("Éjecter"), () => Model.Eject(volume), tip: busy
                    ? Tr("Scan ou copie en cours : arrêtez-le avant d'éjecter") : Tr("Éjecter le disque"));
                eject.IsEnabled = !busy && !Model.Ejecting.Contains(volume.Uuid);
                buttons.Add(eject);
            }
        }
        if (disk != null && !Model.IsScanning(disk.Uuid))
            buttons.Add(Ui.Button(Tr("Retirer"), () =>
            {
                if (Dialogs.Confirm(Tr("Retirer « %@ » de l'inventaire ?", disk.Name),
                    Tr("Les fichiers du disque ne sont pas touchés. Il faudra le rescanner."), Tr("Retirer")))
                    Model.Forget(disk);
            }, "\uE74D", Tr("Retirer de l'inventaire (les fichiers du disque restent)")));

        var card = Ui.Column(Ui.Split(Ui.Text(name, 14, bold: true), [.. buttons]));
        if ((LocalSource.PathOf(disk?.Uuid ?? "") ?? LocalSource.PathOf(volume?.Uuid ?? "")) is { } path)
            card.Children.Add(Ui.Text(path, 11, secondary: true));
        card.Children.Add(Ui.Bar(Math.Max(capacity - free, 0), capacity));
        card.Children.Add(Ui.Text(Tr("%@ libres sur %@", Size(free), Size(capacity))));
        card.Children.Add(Ui.Text(disk == null ? Tr("Jamais scanné") : Summary(disk), secondary: true));
        if (volume != null && Model.Progress.ContainsKey(volume.Uuid)) ScanStatus(card, volume.Uuid);
        if (volume != null && Model.Messages.TryGetValue(volume.Uuid, out var message))
            card.Children.Add(Ui.Text(message));
        _cards.Children.Add(Ui.Card(card));
    }

    private void ScanStatus(StackPanel card, string uuid)
    {
        var bar = Ui.Bar(0, 1);
        var status = Ui.Text("");
        var current = Ui.Text("", 11, wrap: false);
        foreach (var item in new UIElement[] { bar, status, current }) card.Children.Add(item);
        void Update()
        {
            if (!Model.Progress.TryGetValue(uuid, out var progress)) return;
            bar.IsIndeterminate = progress.Listing;
            if (progress.Listing)
            {
                status.Text = Tr("Liste des fichiers…");
                return;
            }
            bar.Maximum = Math.Max(Math.Max(progress.TotalBytes, progress.DoneBytes), 1);
            bar.Value = progress.DoneBytes;
            var text = Tr("%@/%@ fichiers · %@ / %@", progress.DoneFiles, progress.TotalFiles,
                Size(progress.DoneBytes), Size(progress.TotalBytes));
            var speed = progress.ReadBytes / Math.Max((DateTime.Now - Model.StartedAt[uuid]).TotalSeconds, 1);
            if (speed > 1_000_000)
                text += Tr(" · %@/s · reste %@", Size((long)speed), Duration(
                    Math.Max(progress.TotalBytes - progress.DoneBytes, 0) / speed));
            status.Text = text;
            current.Text = progress.CurrentPath;
            current.ToolTip = progress.CurrentPath;
        }
        _progress.Add(Update);
        Update();
    }

    internal static string Duration(double seconds)
    {
        var time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours} h {time.Minutes} min" : $"{(int)Math.Ceiling(time.TotalMinutes)} min";
    }

    protected override void OnProgressed() => _progress.ForEach(update => update());

    private static string Summary(Disk disk)
    {
        List<string> parts = [Tr("%@ fichiers inventoriés (%@)", disk.Files, Size(disk.Size))];
        if (disk.LastScan is { } date)
            parts.Add(Tr("scan %@ le %@", Tr(disk.Status), date.ToString("g")));
        if (disk.Errors > 0) parts.Add(Tr("%@ illisibles", disk.Errors));
        if (disk.Corrupted > 0) parts.Add(Tr("%@ corrompus", disk.Corrupted));
        if (disk.UnreadableFolders > 0) parts.Add(Tr("%@ dossiers inaccessibles", disk.UnreadableFolders));
        return string.Join(" · ", parts);
    }
}
