using System.Windows;
using System.Windows.Controls;
using DiskCore;
using static DiskCore.L10n;

namespace DiskInventory;

/// Liste de fichiers rechargée quand ses paramètres ou les données changent.
public sealed class Report : ModelView
{
    private readonly FileList _list;
    private Func<Database, List<FileRow>> _query;
    private int _version;

    public Report(AppModel model, Func<Database, List<FileRow>> query, string? noteTitle = null) : base(model)
    {
        _query = query;
        Content = _list = new FileList(model, noteTitle ?? Tr("Info"));
    }

    public void Show(Func<Database, List<FileRow>> query, string? noteTitle = null)
    {
        _query = query;
        if (noteTitle != null) _list.NoteTitle = noteTitle;
        OnChanged();
    }

    protected override async void OnChanged()
    {
        var version = ++_version;
        _list.Loading = true;
        var rows = await Model.Load(_query);
        if (version != _version) return;
        _list.Loading = false;
        _list.Rows = rows ?? [];
    }
}

internal static class ReportViews
{
    private static WrapPanel Bar(params UIElement[] children)
    {
        var bar = new WrapPanel { Margin = new Thickness(5) };
        foreach (var child in children) bar.Children.Add(child);
        return bar;
    }

    private static ComboBox DiskPicker(AppModel model, string all, long? selected, Action<long?> changed) =>
        Ui.Picker(model.Disks.Select(d => (d.Name, (long?)d.Id)).Prepend((all, null)), selected, changed);

    public static FrameworkElement AllFiles(AppModel model) => new AllFilesView(model);

    public static FrameworkElement Compare(AppModel model)
    {
        long? first = null, second = null;
        if (model.Disks.Count >= 2) (first, second) = (model.Disks[0].Id, model.Disks[1].Id);
        var kind = Comparison.OnlyFirst;
        var report = new Report(model, _ => []);
        var empty = Ui.Text(Tr("Choisissez deux disques scannés"), 16, secondary: true);
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        var kinds = new ComboBox { Margin = new Thickness(3) };
        var filling = false;

        string Name(long? id, string fallback) => model.Disks.FirstOrDefault(d => d.Id == id)?.Name ?? fallback;
        void Update()
        {
            var ready = first != null && second != null && first != second;
            kinds.Visibility = report.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
            empty.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
            filling = true;
            Ui.Fill(kinds,
            [
                (Tr("Seulement sur %@", Name(first, "A")), Comparison.OnlyFirst),
                (Tr("Seulement sur %@", Name(second, "B")), Comparison.OnlySecond),
                (Tr("Sur les deux"), Comparison.Common),
                (Tr("Même chemin, contenu différent"), Comparison.Conflicts),
            ], kind);
            filling = false;
            if (!ready) return;
            var (a, b, k) = (first!.Value, second!.Value, kind);
            report.Show(d => d.Compare(a, b, k),
                k == Comparison.Common ? Tr("Chemin sur l'autre disque") : Tr("Info"));
        }
        kinds.SelectionChanged += (_, _) =>
        {
            if (filling || kinds.SelectedItem is not ComboBoxItem { Tag: Comparison chosen }) return;
            kind = chosen;
            Update();
        };
        var pickers = Bar(
            Ui.Text(Tr("Disque A")), DiskPicker(model, Tr("Choisir…"), first, v => { first = v; Update(); }),
            Ui.Text(Tr("Disque B")), DiskPicker(model, Tr("Choisir…"), second, v => { second = v; Update(); }),
            kinds);
        Update();
        var body = new Grid();
        body.Children.Add(report);
        body.Children.Add(empty);
        return Ui.Fill(pickers, body);
    }

    public static FrameworkElement Unprotected(AppModel model)
    {
        long? disk = null;
        var minimum = 2;
        var report = new Report(model, d => d.UnderReplicated(null, 2), Tr("Présent sur"));
        void Update()
        {
            var (id, count) = (disk, minimum);
            report.Show(d => d.UnderReplicated(id, count));
        }
        var bar = Bar(
            Ui.Text(Tr("Disque")), DiskPicker(model, Tr("Tous les disques"), disk, v => { disk = v; Update(); }),
            Ui.Picker(Enumerable.Range(2, 5).Select(n => (Tr("Sur moins de %@ disques", n), n)), minimum,
                v => { minimum = v; Update(); }));
        return Ui.Fill(bar, report);
    }

    public static FrameworkElement Duplicates(AppModel model)
    {
        var report = new Report(model, d => d.Duplicates(null), Tr("Sur ce disque"));
        var bar = Bar(Ui.Text(Tr("Disque")),
            DiskPicker(model, Tr("Tous les disques"), null, v => report.Show(d => d.Duplicates(v))));
        return Ui.Fill(bar, report);
    }

    public static FrameworkElement Search(AppModel model)
    {
        var report = new Report(model, _ => []);
        var field = new TextBox { Margin = new Thickness(8), ToolTip = Tr("Nom, dossier ou hash, puis Entrée") };
        var hint = Ui.Text(Tr("Nom, dossier ou hash, puis Entrée"), secondary: true);
        (hint.IsHitTestVisible, hint.Margin) = (false, new Thickness(20, 0, 0, 0));
        field.TextChanged += (_, _) =>
            hint.Visibility = field.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        field.KeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            var text = field.Text;
            report.Show(d => text.Length == 0 ? [] : d.Search(text));
        };
        var search = new Grid();
        search.Children.Add(field);
        search.Children.Add(hint);
        return Ui.Fill(search, report);
    }

    public static FrameworkElement Problems(AppModel model) => new ProblemsView(model);
}

public sealed class AllFilesView : ModelView
{
    private readonly FileList _list;
    private readonly ComboBox _disks, _copies;
    private readonly System.Windows.Threading.DispatcherTimer _typing =
        new() { Interval = TimeSpan.FromMilliseconds(200) };
    private FileFilter _filter = new();
    private List<FileRow> _all = [];

    public AllFilesView(AppModel model) : base(model)
    {
        var text = new TextBox { Margin = new Thickness(8, 8, 8, 0) };
        var hint = Ui.Text(Tr("Filtrer par nom ou dossier"), secondary: true);
        (hint.IsHitTestVisible, hint.Margin) = (false, new Thickness(20, 8, 0, 0));
        // Attend la fin de la frappe avant de refiltrer.
        _typing.Tick += (_, _) => { _typing.Stop(); Apply(); };
        text.TextChanged += (_, _) =>
        {
            hint.Visibility = text.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _filter = _filter with { Text = text.Text };
            _typing.Stop();
            _typing.Start();
        };
        _disks = Ui.Picker<string?>([], null, v => { _filter = _filter with { DiskUuid = v }; Apply(); });
        _copies = Ui.Picker(Enum.GetValues<CopyFilter>().Select(c => (Tr(FileFilter.Title(c)), c)),
            CopyFilter.All, v => { _filter = _filter with { Copies = v }; Apply(); });
        var search = new Grid();
        search.Children.Add(text);
        search.Children.Add(hint);
        var pickers = new WrapPanel { Margin = new Thickness(5) };
        pickers.Children.Add(_disks);
        pickers.Children.Add(_copies);
        Content = Ui.Fill(search, pickers, _list = new FileList(model, Tr("Erreur")));
    }

    private void Apply() => _list.Rows = _filter.Apply(_all);

    protected override async void OnChanged()
    {
        Ui.Fill(_disks, Model.Disks.Select(d => (d.Name, (string?)d.Uuid))
            .Prepend((Tr("Tous les disques"), null)), _filter.DiskUuid);
        _list.Loading = true;
        _all = await Model.Load(d => d.AllFiles()) ?? [];
        _list.Loading = false;
        Apply();
    }
}

public sealed class ProblemsView : ModelView
{
    private readonly ContentControl _failures = new();
    private readonly RowDefinition _bottom = new() { Height = GridLength.Auto };

    public ProblemsView(AppModel model) : base(model)
    {
        var report = new Report(model, d => d.Problems(), Tr("Problème"));
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 150 });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(_bottom);
        var splitter = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch };
        Grid.SetRow(splitter, 1);
        Grid.SetRow(_failures, 2);
        foreach (var child in new UIElement[] { report, splitter, _failures }) grid.Children.Add(child);
        Content = grid;
    }

    protected override async void OnChanged()
    {
        var failures = await Model.Load(d => d.CopyFailures()) ?? [];
        _bottom.Height = failures.Count == 0 ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        _failures.Content = failures.Count == 0 ? null : Ui.Fill(
            Ui.Text(Tr("%@ fichiers non copiés", failures.Count), bold: true), Dialogs.FailureList(failures));
    }
}
