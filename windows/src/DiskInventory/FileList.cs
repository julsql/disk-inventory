using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using DiskCore;
using static DiskCore.L10n;

namespace DiskInventory;

/// Ligne de la vue « Liste ».
public sealed class ListItem(FileRow row, string? location)
{
    public FileRow Row { get; } = row;
    public string? Location { get; } = location;
    public bool Connected => Location != null;
    public string OpenTip => Connected ? Tr("Afficher dans l'Explorateur") : Tr("Disque non branché");
    public string Icon => FileList.IconFor(Row.Name);
    public string Size => L10n.Size(Row.Size);
    public string Copies => Row.Copies == 0 ? "—" : $"{Row.Copies}";
    public bool Single => Row.DiskCount == 1;
}

/// Ligne de la vue « Dossiers ».
public sealed class TreeItem(VisibleNode visible, string? location, bool open)
{
    public int Depth { get; } = visible.Depth;
    public Node Node { get; } = visible.Node;
    public string? Location { get; } = location;
    public bool Connected => Location != null;
    public string OpenTip => Connected ? Tr("Afficher dans l'Explorateur") : Tr("Disque non branché");
    public Thickness Indent { get; } = new(visible.Depth * 16, 0, 0, 0);
    public string Chevron => Node.Children == null ? "" : open ? "\uE70D" : "\uE76C";
    public string ChevronTip => open ? Tr("Replier") : Tr("Déplier");
    public string Icon => Node.FileId == null ? "\uE8B7" : FileList.IconFor(Node.Name);
    public string Size => L10n.Size(Node.Size);
    public bool Single => Node.Alone > 0;
}

/// Liste de résultats commune à tous les rapports : liste triable ou arborescence.
public sealed class FileList : UserControl
{
    private const int Limit = 5000;

    private readonly AppModel _model;
    private readonly DataGrid _files, _folders;
    private readonly DataGridColumn _note, _media, _diskColumn, _pathColumn, _copiesColumn, _sizeColumn, _countColumn;
    private readonly ProgressBar _loading = new() { IsIndeterminate = true, Width = 60, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock _summary = Ui.Text("", wrap: false);
    private readonly TextBlock _limit = Ui.Text(Tr("(%@ affichés)", Limit), secondary: true, wrap: false);
    private readonly ComboBox _categories, _formats;
    private readonly Button _csv;
    private readonly DockPanel _paths = new() { Margin = new Thickness(8) };
    private readonly TextBox _pathText = new()
    {
        IsReadOnly = true, BorderThickness = new Thickness(0), Background = null, MaxHeight = 90,
        TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly HashSet<string> _expanded = [];
    private IReadOnlyList<FileRow> _rows = [];
    private List<FileRow> _filtered = [];
    private List<Node> _tree = [];
    private TypeFilter _type = new();
    /// Modifié par le test de démarrage, pour afficher aussi la vue « Liste ».
    internal static bool StartAsTree { get; set; } = true;

    private ObservableCollection<TreeItem> _items = [];
    private bool _asTree = StartAsTree;
    private (string Member, bool Descending)? _sort;
    private bool _filling;

    public static string IconFor(string name) => Categories.Of(name) switch
    {
        Category.Photos => "\uEB9F",
        Category.Videos => "\uE714",
        Category.Audio => "\uE8D6",
        Category.Documents => "\uE8A5",
        _ => "\uE7C3",
    };

    public IReadOnlyList<FileRow> Rows
    {
        set { _rows = value; Update(); }
    }

    public bool Loading
    {
        set => _loading.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public string NoteTitle
    {
        set => _note.Header = value;
    }

    public FileList(AppModel model, string noteTitle)
    {
        _model = model;
        Loading = false;
        _limit.ToolTip = Tr("Tout est dans le CSV");
        _limit.Margin = new Thickness(8, 0, 0, 0);

        _files = Grid();
        _files.Columns.Add(OpenColumn());
        _files.Columns.Add(NameColumn(tree: false, "Row.Name"));
        _files.Columns.Add(_diskColumn = Column(Tr("Disque"), "Row.DiskName", 110));
        _files.Columns.Add(_pathColumn = Column(Tr("Chemin"), "Row.Path", 1, tip: "Row.FullPath", star: true));
        _files.Columns.Add(Column(Tr("Taille"), "Size", 80, sort: "Row.Size"));
        _files.Columns.Add(_copiesColumn = Column(Tr("Copies"), "Copies", 72, sort: "Row.Copies"));
        _files.Columns.Add(Column(Tr("Disques"), "Row.DiskCount", 60, warning: true));
        _files.Columns.Add(_note = Column(noteTitle, "Row.Note", 150, tip: "Row.Note"));
        _files.Columns.Add(_media = Column(Tr("Média"), "Row.Media", 150, tip: "Row.Media"));
        _files.Sorting += (_, e) =>
        {
            e.Handled = true;
            var descending = e.Column.SortDirection == ListSortDirection.Ascending;
            _sort = (e.Column.SortMemberPath, descending);
            foreach (var column in _files.Columns) column.SortDirection = null;
            e.Column.SortDirection = descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
            Update();
        };

        _folders = Grid();
        _folders.CanUserSortColumns = false;
        _folders.Columns.Add(OpenColumn());
        _folders.Columns.Add(NameColumn(tree: true, null));
        _folders.Columns.Add(Column(Tr("Copies"), "Node.Status", 220, warning: true));
        _folders.Columns.Add(_countColumn = Column(Tr("Fichiers"), "Node.Files", 70));
        _folders.Columns.Add(_sizeColumn = Column(Tr("Taille"), "Size", 80));

        _categories = Ui.Picker(
            Enum.GetValues<Category>().Select(c => (Tr(c.Title()), c)), Category.All,
            value => { _type = new TypeFilter(value); Update(); });
        _formats = Ui.Picker<string?>([], null, value =>
        {
            if (_filling || value == _type.Format) return;
            _type = _type with { Format = value };
            Update();
        });

        var views = Ui.Picker([(Tr("Dossiers"), true), (Tr("Liste"), false)], _asTree,
            value => { _asTree = value; Update(); });
        _csv = Ui.Button(Tr("Exporter en CSV"), () => _model.ExportCsv(_filtered), "\uE9F9");

        var header = Ui.Split(Ui.Row(_loading, _summary, _limit), views, _csv);
        header.Margin = new Thickness(8, 8, 8, 4);
        var types = new WrapPanel { Margin = new Thickness(5, 0, 5, 5) };
        types.Children.Add(_categories);
        types.Children.Add(_formats);

        var buttons = Ui.Row(
            Ui.Button(Tr("Copier vers…"), () => RequestCopy(SelectedRows())),
            Ui.Button(Tr("Afficher dans l'Explorateur"), () => Reveal(), "\uE838"),
            Ui.Button(Tr("Copier le chemin"), () => CopyPaths(), "\uE8C8"));
        DockPanel.SetDock(buttons, Dock.Right);
        _paths.Children.Add(buttons);
        _paths.Children.Add(_pathText);

        var grids = new Grid();
        grids.Children.Add(_files);
        grids.Children.Add(_folders);
        var layout = new DockPanel();
        foreach (var top in new FrameworkElement[] { header, types })
        {
            DockPanel.SetDock(top, Dock.Top);
            layout.Children.Add(top);
        }
        DockPanel.SetDock(_paths, Dock.Bottom);
        layout.Children.Add(_paths);
        layout.Children.Add(grids);
        Content = layout;
        SizeChanged += (_, e) => Adapt(e.NewSize.Width);
        Update();
    }

    private DataGrid Grid()
    {
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Extended,
            HeadersVisibility = DataGridHeadersVisibility.Column, CanUserReorderColumns = false,
            GridLinesVisibility = DataGridGridLinesVisibility.None, EnableRowVirtualization = true,
            ContextMenu = new ContextMenu(),
        };
        grid.SelectionChanged += (_, _) => ShowSelection();
        // Sans menu sur une zone vide.
        grid.ContextMenuOpening += (_, e) =>
        {
            if (grid.SelectedItems.Count == 0) e.Handled = true;
            else FillMenu(grid.ContextMenu);
        };
        grid.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left
                || ItemsControl.ContainerFromElement(grid, (DependencyObject)e.OriginalSource) is not DataGridRow row)
                return;
            // Double-clic : déplie un dossier, montre un fichier dans l'Explorateur.
            if (row.Item is TreeItem { Node.Children: not null } folder) Toggle(folder.Node.Id);
            else if (row.Item is TreeItem { Location: { } path }) _model.Reveal([path]);
            else if (row.Item is ListItem { Location: { } file }) _model.Reveal([file]);
        };
        return grid;
    }

    private static DataGridTextColumn Column(
        string title, string path, double width, string? sort = null, string? tip = null,
        bool warning = false, bool star = false)
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
        if (tip != null) style.Setters.Add(new Setter(ToolTipProperty, new Binding(tip)));
        if (warning)
        {
            var trigger = new DataTrigger { Binding = new Binding("Single"), Value = true };
            trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, Ui.Warning));
            style.Triggers.Add(trigger);
        }
        return new DataGridTextColumn
        {
            Header = title, Binding = new Binding(path) { Mode = BindingMode.OneWay }, ElementStyle = style,
            SortMemberPath = sort ?? path,
            Width = star ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width),
            MinWidth = star ? 120 : 0,
        };
    }

    private DataGridTemplateColumn OpenColumn()
    {
        var button = new FrameworkElementFactory(typeof(Button));
        button.SetValue(ContentProperty, "\uE838");
        button.SetValue(FontFamilyProperty, new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"));
        button.SetValue(PaddingProperty, new Thickness(4, 0, 4, 0));
        button.SetValue(BorderThicknessProperty, new Thickness(0));
        button.SetValue(BackgroundProperty, System.Windows.Media.Brushes.Transparent);
        button.SetBinding(IsEnabledProperty, new Binding("Connected") { Mode = BindingMode.OneWay });
        button.SetBinding(ToolTipProperty, new Binding("OpenTip") { Mode = BindingMode.OneWay });
        button.SetValue(ToolTipService.ShowOnDisabledProperty, true);
        button.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((s, _) =>
        {
            var item = ((FrameworkElement)s).DataContext;
            if (((item as ListItem)?.Location ?? (item as TreeItem)?.Location) is { } path) _model.Reveal([path]);
        }));
        return new DataGridTemplateColumn
        {
            CellTemplate = new DataTemplate { VisualTree = button }, Width = 36, CanUserSort = false,
        };
    }

    private DataGridTemplateColumn NameColumn(bool tree, string? sort)
    {
        static FrameworkElementFactory Glyph(string path)
        {
            var glyph = new FrameworkElementFactory(typeof(TextBlock));
            glyph.SetBinding(TextBlock.TextProperty, new Binding(path) { Mode = BindingMode.OneWay });
            glyph.SetValue(TextBlock.FontFamilyProperty,
                new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"));
            glyph.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            glyph.SetValue(MarginProperty, new Thickness(0, 0, 6, 0));
            return glyph;
        }
        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        row.SetValue(BackgroundProperty, System.Windows.Media.Brushes.Transparent);
        // Infobulle active sur toute la largeur de la cellule.
        row.SetBinding(ToolTipProperty, new Binding(tree ? "Node.Path" : "Row.FullPath") { Mode = BindingMode.OneWay });
        if (tree)
        {
            row.SetBinding(MarginProperty, new Binding("Indent") { Mode = BindingMode.OneWay });
            var chevron = Glyph("Chevron");
            chevron.SetValue(WidthProperty, 16.0);
            chevron.SetValue(TextBlock.FontSizeProperty, 10.0);
            chevron.SetValue(TextBlock.BackgroundProperty, System.Windows.Media.Brushes.Transparent);
            chevron.SetBinding(ToolTipProperty, new Binding("ChevronTip") { Mode = BindingMode.OneWay });
            chevron.AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler((s, e) =>
            {
                if (((FrameworkElement)s).DataContext is not TreeItem { Node.Children: not null } item) return;
                e.Handled = true;
                Toggle(item.Node.Id);
            }));
            row.AppendChild(chevron);
        }
        row.AppendChild(Glyph("Icon"));
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(tree ? "Node.Name" : "Row.Name") { Mode = BindingMode.OneWay });
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        name.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        row.AppendChild(name);
        return new DataGridTemplateColumn
        {
            Header = Tr("Nom"), CellTemplate = new DataTemplate { VisualTree = row },
            Width = tree ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(190),
            MinWidth = 130, SortMemberPath = sort, CanUserSort = sort != null,
        };
    }

    /// Masque les colonnes secondaires quand la fenêtre est étroite. Le chemin reste
    /// accessible par l'infobulle et la barre du bas.
    private void Adapt(double width)
    {
        static Visibility From(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        _diskColumn.Visibility = From(width >= 500);
        _pathColumn.Visibility = From(width >= 620);
        _copiesColumn.Visibility = From(width >= 760);
        _note.Visibility = From(width >= 900);
        _media.Visibility = From(width >= 1100);
        _sizeColumn.Visibility = From(width >= 480);
        _countColumn.Visibility = From(width >= 600);
    }

    private void Update()
    {
        _filtered = _type.Apply(_rows);
        var formats = _type.Formats(_rows);
        // Garde le format choisi dans le menu même s'il n'a plus de fichier.
        if (_type.Format is { } chosen && formats.All(f => f.Name != chosen)) formats.Add((chosen, 0));
        _filling = true;
        Ui.Fill(_formats, formats
            .Select(f => ($"{(f.Name.Length == 0 ? Tr("sans extension") : f.Name)} ({f.Count})", (string?)f.Name))
            .Prepend((Tr("Tous les formats"), null)), _type.Format);
        _filling = false;

        _files.Visibility = _asTree ? Visibility.Collapsed : Visibility.Visible;
        _folders.Visibility = _asTree ? Visibility.Visible : Visibility.Collapsed;
        if (_asTree)
        {
            _tree = Tree.Build(_filtered);
            ShowTree();
        }
        else
        {
            var sorted = _sort is { } sort ? Sorted(sort.Member, sort.Descending) : _filtered;
            _files.ItemsSource = sorted.Take(Limit)
                .Select(row => new ListItem(row, _model.PathFor(row.DiskUuid, row.Path))).ToList();
        }
        _summary.Text = Tr("%@ fichiers · %@", _filtered.Count, Size(_filtered.Sum(r => r.Size)));
        _limit.Visibility = !_asTree && _filtered.Count > Limit ? Visibility.Visible : Visibility.Collapsed;
        _csv.IsEnabled = _filtered.Count > 0;
        ShowSelection();
    }

    private IEnumerable<FileRow> Sorted(string member, bool descending)
    {
        Func<FileRow, object> key = member switch
        {
            "Row.Name" => r => r.Name,
            "Row.DiskName" => r => r.DiskName,
            "Row.Path" => r => r.Path,
            "Row.Size" => r => r.Size,
            "Row.Copies" => r => r.Copies,
            "Row.DiskCount" => r => r.DiskCount,
            "Row.Note" => r => r.Note,
            _ => r => r.Media,
        };
        return descending ? _filtered.OrderByDescending(key) : _filtered.OrderBy(key);
    }

    private TreeItem Item(VisibleNode visible) => new(
        visible, _model.PathFor(visible.Node.DiskUuid, visible.Node.RelativePath),
        _expanded.Contains(visible.Node.Id));

    private void ShowTree()
    {
        var selected = _folders.SelectedItems.Cast<TreeItem>().Select(i => i.Node.Id).ToHashSet();
        _items = new(Tree.Visible(_tree, _expanded).Select(Item));
        _folders.ItemsSource = _items;
        foreach (var item in _items.Where(i => selected.Contains(i.Node.Id))) _folders.SelectedItems.Add(item);
    }

    private void Toggle(string id)
    {
        var index = _items.ToList().FindIndex(i => i.Node.Id == id);
        if (index < 0) return;
        var (node, depth) = (_items[index].Node, _items[index].Depth);
        var selected = _folders.SelectedItems.Contains(_items[index]);
        var open = !_expanded.Remove(id);
        if (open) _expanded.Add(id);
        else
            while (index + 1 < _items.Count && _items[index + 1].Depth > depth) _items.RemoveAt(index + 1);
        _items[index] = Item(new VisibleNode(node, depth));
        if (selected) _folders.SelectedItems.Add(_items[index]);
        if (!open) return;
        var position = index;
        foreach (var child in Tree.Visible(node.Children ?? [], _expanded, depth + 1))
            _items.Insert(++position, Item(child));
    }

    private List<Node> SelectedNodes() => Tree.Selected(
        _folders.SelectedItems.Cast<TreeItem>().Select(i => i.Node.Id).ToHashSet(), _tree);

    private List<ListItem> SelectedItems() => _files.Items.Cast<ListItem>()
        .Where(_files.SelectedItems.Contains).ToList();

    private List<FileRow> SelectedRows() => _asTree
        ? Tree.Rows(SelectedNodes(), _filtered)
        : SelectedItems().Select(i => i.Row).ToList();

    private List<(string Path, string? Location)> Targets() => _asTree
        ? SelectedNodes().Select(n => (n.Path, _model.PathFor(n.DiskUuid, n.RelativePath))).ToList()
        : SelectedItems().Select(i => (i.Row.FullPath, i.Location)).ToList();

    private void Reveal() => _model.Reveal(Targets().Select(t => t.Location).OfType<string>().ToList());

    private void CopyPaths() => Ui.CopyText(string.Join("\n", Targets().Select(t => t.Path)));

    private void RequestCopy(List<FileRow> rows)
    {
        if (rows.Count > 0) Dialogs.Copy(_model, rows);
    }

    /// Chemin complet de la sélection, sur autant de lignes que nécessaire.
    private void ShowSelection()
    {
        var targets = Targets();
        _paths.Visibility = targets.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _pathText.Text = string.Join("\n", targets.Select(t => t.Path));
    }

    private void FillMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        void Add(string title, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = title, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add(Tr("Afficher dans l'Explorateur"), Reveal, Targets().Any(t => t.Location != null));
        Add(Tr("Copier le chemin complet"), CopyPaths);
        Add(Tr("Copier vers un autre disque…"), () => RequestCopy(SelectedRows()));
        if (!_asTree)
            Add(Tr("Copier le hash"),
                () => Ui.CopyText(string.Join("\n", SelectedItems().Select(i => i.Row.Hash))));
    }
}
