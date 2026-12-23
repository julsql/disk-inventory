using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using DiskCore;
using static DiskCore.L10n;

namespace DiskInventory;

public sealed class StatsView : ModelView
{
    private readonly ComboBox _disk;
    private readonly ProgressBar _loading = new() { IsIndeterminate = true, Width = 80, Margin = new Thickness(10) };
    private readonly StackPanel _body = new();
    private List<FileRow> _all = [];
    private string? _selected;

    public StatsView(AppModel model) : base(model)
    {
        _disk = Ui.Picker<string?>([], null, value => { _selected = value; Draw(); });
        var panel = Ui.Column(Ui.Row(Ui.Text(Tr("Disque")), _disk, _loading), _body);
        panel.Margin = new Thickness(16);
        Content = new ScrollViewer { Content = panel };
    }

    protected override async void OnChanged()
    {
        Ui.Fill(_disk, Model.Disks.Select(d => (d.Name, (string?)d.Uuid))
            .Prepend((Tr("Tous les disques"), null)), _selected);
        _loading.Visibility = Visibility.Visible;
        _all = await Model.Load(d => d.AllFiles()) ?? [];
        _loading.Visibility = Visibility.Collapsed;
        Draw();
    }

    private async void Draw()
    {
        var (rows, disk) = (_all, _selected);
        var stats = await Task.Run(() => Stats.Compute(rows, disk));
        if (rows != _all || disk != _selected) return;
        _body.Children.Clear();

        var tiles = new UniformGrid { Rows = 1, Margin = new Thickness(0, 8, 0, 8) };
        tiles.Children.Add(Tile(Tr("Fichiers"), $"{stats.Total.Files}", Size(stats.Total.Size)));
        tiles.Children.Add(Tile(Tr("Sans copie"), Size(stats.Unsaved.Size),
            Tr("%@ fichiers · %@", stats.Unsaved.Files, Percent(stats.Unsaved.Size, stats.Total.Size)),
            stats.Unsaved.Files > 0));
        tiles.Children.Add(Tile(Tr("Récupérable"), Size(stats.Duplicates.Size),
            Tr("%@ doublons sur un disque", stats.Duplicates.Files)));
        tiles.SizeChanged += (_, e) => (tiles.Rows, tiles.Columns) =
            e.NewSize.Width < 500 ? (0, 1) : (1, 0);
        _body.Children.Add(tiles);

        Section(Tr("Redondance"), [stats.Unsaved, stats.Twice, stats.More, stats.Unknown], stats.Total.Size);
        Section(Tr("Par type"), stats.CategoryShares, stats.Total.Size);
        Section(Tr("Formats les plus lourds"), stats.Formats, stats.Total.Size);
        if (disk != null || stats.Disks.Count == 0) return;
        var perDisk = Ui.Column(Ui.Text(Tr("Sans copie, par disque"), bold: true));
        foreach (var share in stats.Disks)
            perDisk.Children.Add(Line(share.Total.Label, share.Unsaved, share.Total.Size));
        _body.Children.Add(Ui.Card(perDisk));
    }

    private static string Percent(long size, long total) => ((double)size / Math.Max(total, 1)).ToString("P0");

    private static Border Tile(string title, string value, string detail, bool warning = false)
    {
        var header = Ui.Text(warning ? $"⚠ {title}" : title, color: warning ? Ui.Warning : null, wrap: false);
        var card = Ui.Card(Ui.Column(header, Ui.Text(value, 24, bold: true, wrap: false),
            Ui.Text(detail, 11, secondary: true, wrap: false)));
        card.Margin = new Thickness(0, 0, 10, 0);
        return card;
    }

    private void Section(string title, IEnumerable<Share> shares, long total)
    {
        var panel = Ui.Column(Ui.Text(title, bold: true));
        foreach (var share in shares.Where(s => s.Files > 0))
            panel.Children.Add(Line(share.Label, share, total));
        _body.Children.Add(Ui.Card(panel));
    }

    /// Une seule teinte : la longueur porte la valeur, le texte porte l'identité.
    private static StackPanel Line(string label, Share share, long total)
    {
        var detail = Tr("%@ · %@ fichiers · %@", Size(share.Size), share.Files, Percent(share.Size, total));
        var value = Ui.Text(detail, secondary: true, wrap: false);
        value.Margin = new Thickness(8, 0, 0, 0);
        var line = Ui.Column(Ui.Split(Ui.Text(label, wrap: false), value), Ui.Bar(share.Size, total));
        line.ToolTip = $"{label} : {detail}";
        line.Margin = new Thickness(0, 6, 0, 0);
        return line;
    }
}
