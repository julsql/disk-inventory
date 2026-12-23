using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using DiskCore;
using static DiskCore.L10n;

namespace DiskInventory;

/// Doublons regroupés par dossiers identiques, dossiers copiés ailleurs et fichiers.
public sealed class DuplicatesView : ModelView
{
    private enum Tab { Folders, Covered, Files, List }

    private const int Page = 100, Locations = 6;
    private readonly Dictionary<Tab, RadioButton> _tabs = [];
    private readonly ComboBox _disks;
    private readonly CheckBox _global;
    private readonly FrameworkElement _search;
    private readonly TextBox _text = new() { Width = 240, Margin = new Thickness(3) };
    private readonly System.Windows.Threading.DispatcherTimer _typing =
        new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly TextBlock _total = Ui.Text("", 14, bold: true);
    private readonly TextBlock _hint = Ui.Text("", secondary: true);
    private readonly StackPanel _groups = new() { Margin = new Thickness(8, 0, 8, 8) };
    private readonly ScrollViewer _scroll;
    private readonly Report _list;
    private readonly FrameworkElement _results;
    private DuplicateReport _report = DuplicateReport.Empty;
    private Tab _tab = Tab.Folders;
    private long? _disk;
    private int _shown = Page, _version;
    private bool _loading = true;

    public DuplicatesView(AppModel model) : base(model)
    {
        var tabs = new WrapPanel { Margin = new Thickness(8, 8, 8, 0) };
        foreach (var tab in Enum.GetValues<Tab>())
        {
            var button = new RadioButton { Margin = new Thickness(0, 0, 16, 0), IsChecked = tab == _tab };
            button.Checked += (_, _) => { _tab = tab; Reset(); };
            tabs.Children.Add(_tabs[tab] = button);
        }
        _disks = Ui.Picker<long?>([], null, v =>
        {
            _disk = v;
            if (v == null) _list!.Show(d => d.Duplicates(null));
            else _list!.Show(d => d.Duplicates(v));
            Reset();
        });
        _global = new CheckBox
        {
            Content = Tr("Compter les copies entre disques"), Margin = new Thickness(8, 3, 8, 3),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _global.Click += (_, _) => { _shown = Page; OnChanged(); };
        var hint = Ui.Text(Tr("Filtrer par nom ou dossier"), secondary: true);
        (hint.IsHitTestVisible, hint.Margin) = (false, new Thickness(12, 0, 0, 0));
        var search = new Grid();
        search.Children.Add(_text);
        search.Children.Add(hint);
        _search = search;
        _typing.Tick += (_, _) => { _typing.Stop(); Reset(); };
        _text.TextChanged += (_, _) =>
        {
            hint.Visibility = _text.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _typing.Stop();
            _typing.Start();
        };
        var filters = new WrapPanel { Margin = new Thickness(5) };
        filters.Children.Add(Ui.Text(Tr("Disque")));
        filters.Children.Add(_disks);
        filters.Children.Add(_global);
        filters.Children.Add(search);

        var header = Ui.Column(_total, _hint);
        header.Margin = new Thickness(8, 0, 8, 8);
        _scroll = new ScrollViewer { Content = _groups };
        _results = Ui.Fill(header, _scroll);
        _list = new Report(model, d => d.Duplicates(null), Tr("Sur ce disque"));
        var body = new Grid();
        body.Children.Add(_results);
        body.Children.Add(_list);
        Content = Ui.Fill(tabs, filters, body);
        Reset();
    }

    protected override async void OnChanged()
    {
        Ui.Fill(_disks, Model.Disks.Select(d => (d.Name, (long?)d.Id))
            .Prepend((Tr("Tous les disques"), null)), _disk);
        var version = ++_version;
        var sameDisk = _global.IsChecked != true;
        _loading = true;
        Show();
        var report = await Model.Load(d => Duplicates.Find(d.AllFiles(), sameDisk));
        if (version != _version) return;
        _loading = false;
        _report = report ?? DuplicateReport.Empty;
        Show();
    }

    private void Reset()
    {
        _shown = Page;
        _scroll?.ScrollToTop();
        if (_scroll != null) Show();
    }

    private List<DuplicateGroup> Visible()
    {
        var groups = _tab switch
        {
            Tab.Folders => _report.Folders,
            Tab.Covered => _report.Covered,
            Tab.Files => _report.Files,
            _ => [],
        };
        var uuid = Model.Disks.FirstOrDefault(d => d.Id == _disk)?.Uuid;
        var text = _text.Text;
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        return [.. groups.Where(group =>
            (uuid == null || group.Locations.Any(l => l.DiskUuid == uuid))
            && (text.Length == 0 || group.Locations.Any(l => compare.IndexOf(l.Path, text, options) >= 0)))];
    }

    private void Show()
    {
        _tabs[Tab.Folders].Content = Tr("Dossiers identiques (%@)", _report.Folders.Count);
        _tabs[Tab.Covered].Content = Tr("Dossiers copiés ailleurs (%@)", _report.Covered.Count);
        _tabs[Tab.Files].Content = Tr("Fichiers (%@)", _report.Files.Count);
        _tabs[Tab.List].Content = Tr("Liste détaillée");
        var list = _tab == Tab.List;
        _list.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
        _results.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
        _global.Visibility = _search.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
        if (list) return;

        var groups = Visible();
        _total.Text = Tr("%@ récupérables", L10n.Size(groups.Sum(g => g.Reclaimable)));
        _total.Visibility = _tab == Tab.Covered ? Visibility.Collapsed : Visibility.Visible;
        _hint.Text = _tab switch
        {
            Tab.Folders => Tr("Ces dossiers ont exactement le même contenu : un seul exemplaire suffit."),
            Tab.Covered => Tr("Chaque fichier de ces dossiers existe aussi ailleurs, réparti dans les dossiers listés."),
            _ => Tr("Fichiers en double qui ne font pas partie d'un dossier identique."),
        };
        _groups.Children.Clear();
        if (groups.Count == 0)
        {
            _groups.Children.Add(Ui.Text(_loading ? "…" : Tr("Aucun doublon"), 18, bold: true));
            return;
        }
        foreach (var group in groups.Take(_shown)) _groups.Children.Add(Card(group));
        if (groups.Count > _shown)
        {
            var more = Ui.Button(Tr("Afficher plus (%@ restants)", groups.Count - _shown),
                () => { _shown += Page; Show(); });
            more.HorizontalAlignment = HorizontalAlignment.Left;
            _groups.Children.Add(more);
        }
    }

    private Border Card(DuplicateGroup group)
    {
        var summary = group.Kind switch
        {
            DuplicateKind.Folders => Tr("%@ exemplaires · %@ fichiers · %@ chacun",
                group.Locations.Count, group.Files, L10n.Size(group.Size)),
            DuplicateKind.Covered => Tr("%@ fichiers · %@", group.Files, L10n.Size(group.Size)),
            _ => Tr("%@ exemplaires · %@ chacun", group.Locations.Count, L10n.Size(group.Size)),
        };
        var icon = Ui.Icon(group.Kind == DuplicateKind.Files ? "\uE8A5" : "\uE8B7");
        var name = Ui.Text(group.Name, 14, bold: true);
        name.Margin = new Thickness(8, 0, 12, 0);
        var title = Ui.Row(icon, name, Ui.Text(summary, secondary: true));
        var header = group.Kind == DuplicateKind.Covered
            ? Ui.Split(title)
            : Ui.Split(title, Ui.Text(Tr("%@ récupérables", L10n.Size(group.Reclaimable)), color: Ui.Warning));
        var card = Ui.Column(header);
        var rows = new StackPanel();
        card.Children.Add(rows);
        for (var i = 0; i < Math.Min(group.Locations.Count, Locations); i++) rows.Children.Add(Row(group, i));
        if (group.Locations.Count > Locations)
        {
            Button? more = null;
            more = Ui.Button(Tr("Voir %@ autres emplacements", group.Locations.Count - Locations), () =>
            {
                for (var i = Locations; i < group.Locations.Count; i++) rows.Children.Add(Row(group, i));
                card.Children.Remove(more);
            });
            more.HorizontalAlignment = HorizontalAlignment.Left;
            card.Children.Add(more);
        }
        return Ui.Card(card);
    }

    private DockPanel Row(DuplicateGroup group, int index)
    {
        var location = group.Locations[index];
        var path = Model.PathFor(location.DiskUuid, location.Path);
        var full = Mounts.FullPath(location.DiskUuid, location.DiskName, location.Path);
        var parts = location.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var parent = string.Join(" ▸ ", parts.SkipLast(1));
        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, ToolTip = full,
        };
        text.Inlines.Add(new Run($"{location.DiskName}   ") { FontWeight = FontWeights.SemiBold });
        if (parent.Length > 0) text.Inlines.Add(new Run($"{parent} ▸ "));
        text.Inlines.Add(new Run(parts.LastOrDefault() ?? Tr("racine du disque")) { FontWeight = FontWeights.Bold });

        var right = new List<UIElement>();
        if (group.Kind == DuplicateKind.Covered)
            right.Add(Ui.Text(index == 0
                ? Tr("ce dossier") : Tr("contient %@ de ces fichiers", location.Matched), secondary: index > 0));
        var reveal = Ui.Button(Tr("Afficher dans l'Explorateur"), () => Model.Reveal([path!]), "\uE838",
            path == null ? Tr("Disque non branché") : null);
        reveal.IsEnabled = path != null;
        right.Add(reveal);
        right.Add(Ui.Button(Tr("Copier le chemin"), () => Ui.CopyText(path ?? full), "\uE8C8"));
        // Un dossier « copié ailleurs » : seul lui est redondant, pas ceux qui ont les copies.
        var trash = Ui.Button(Tr("Mettre à la corbeille"),
            () => Model.Trash(location, group.Kind == DuplicateKind.Files ? 1 : group.Files, group.Size),
            "\uE74D", path == null ? Tr("Disque non branché") : null);
        trash.IsEnabled = path != null && location.Path.Length > 0 && !Model.IsBusy && !Model.IsDeleting;
        if (group.Kind == DuplicateKind.Covered && index > 0) trash.Visibility = Visibility.Hidden;
        right.Add(trash);
        var row = Ui.Split(text, [.. right]);
        row.Margin = new Thickness(0, 6, 0, 0);
        return row;
    }
}
