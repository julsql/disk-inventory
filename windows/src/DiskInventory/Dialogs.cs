using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Text.RegularExpressions;
using DiskCore;
using static DiskCore.L10n;

namespace DiskInventory;

internal static class Dialogs
{
    private static Window Create(string title, double width, double height = 0)
    {
        var window = new Window
        {
            Title = title, Width = width, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
            Owner = Application.Current.MainWindow, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        if (height > 0) window.Height = height;
        else window.SizeToContent = SizeToContent.Height;
        return window;
    }

    private static StackPanel Buttons(params Button[] buttons)
    {
        var row = Ui.Row(buttons);
        row.HorizontalAlignment = HorizontalAlignment.Right;
        row.Margin = new Thickness(0, 12, 0, 0);
        return row;
    }

    private static Button Primary(Button button)
    {
        button.IsDefault = true;
        button.SetResourceReference(FrameworkElement.StyleProperty, "AccentButtonStyle");
        return button;
    }

    private static Button Escape(Button button)
    {
        button.IsCancel = true;
        return button;
    }

    /// Contenu : en-tête, partie extensible, pied.
    private static Grid Layout(UIElement header, UIElement body, UIElement footer)
    {
        var grid = new Grid { Margin = new Thickness(20) };
        foreach (var height in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            grid.RowDefinitions.Add(new RowDefinition { Height = height });
        Grid.SetRow(body, 1);
        Grid.SetRow(footer, 2);
        foreach (var child in new[] { header, body, footer }) grid.Children.Add(child);
        return grid;
    }

    public static void Alert(string title, string message) =>
        MessageBox.Show(Application.Current.MainWindow, message, title);

    public static bool Confirm(string title, string message, string action)
    {
        var window = Create(Tr("Inventaire des disques"), 420);
        var confirm = Ui.Button(action, () => window.DialogResult = true);
        var panel = Ui.Column(Ui.Text(title, 16, bold: true), Ui.Text(message),
            Buttons(confirm, Escape(Ui.Button(Tr("Annuler"), () => { }))));
        panel.Margin = new Thickness(20);
        window.Content = panel;
        return window.ShowDialog() == true;
    }

    public static void Copy(AppModel model, IReadOnlyList<FileRow> requested)
    {
        var sources = requested.Select(r => r.DiskUuid).ToHashSet();
        // Une destination ne peut pas être l'unique source.
        var candidates = model.Volumes.Where(v => !(sources.Count == 1 && sources.Contains(v.Uuid))).ToList();
        var window = Create(Tr("Copier vers un autre disque"), 440);
        var destination = candidates.FirstOrDefault()?.Uuid;
        var summary = Ui.Text("");
        var space = Ui.Text("", color: Ui.Warning);
        var folder = new TextBox
        {
            Text = sources.Count > 1 ? Tr("Copies")
                : Tr("Copie de ") + requested.Select(r => r.DiskName).Order().FirstOrDefault(),
        };
        var skip = new CheckBox { Content = Ui.Text(Tr("Ignorer les contenus déjà présents sur la destination")) };
        List<FileRow> Rows() => requested.Where(r => r.DiskUuid != destination).ToList();
        var copy = Primary(Ui.Button(Tr("Copier"), () =>
        {
            var chosen = candidates.First(v => v.Uuid == destination);
            model.Copy(Rows(), chosen, folder.Text, skip.IsChecked == true);
            window.Close();
        }));
        void Update()
        {
            var rows = Rows();
            var bytes = rows.Sum(r => r.Size);
            var chosen = candidates.FirstOrDefault(v => v.Uuid == destination);
            summary.Text = Tr("%@ fichiers · %@", rows.Count, Size(bytes));
            space.Text = candidates.Count == 0 ? Tr("Branchez un autre disque.")
                : chosen != null && chosen.Free < bytes
                    ? Tr("Espace probablement insuffisant sur %@.", chosen.Name) : "";
            space.Visibility = space.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            copy.IsEnabled = chosen != null && rows.Count > 0;
        }
        var picker = Ui.Picker(
            candidates.Select(v => (Tr("%@ (%@ libres)", v.Name, Size(v.Free)), (string?)v.Uuid))
                .Prepend((Tr("Choisir…"), null)),
            destination, value => { destination = value; Update(); });
        picker.MaxWidth = double.PositiveInfinity;
        Update();
        var panel = Ui.Column(
            Ui.Text(Tr("Copier vers un autre disque"), 16, bold: true), summary,
            Ui.Text(Tr("Destination")), picker,
            Ui.Text(Tr("Dossier sur la destination (vide : racine)")), folder, skip, space,
            Ui.Text(Tr("L'arborescence est conservée. Aucun fichier existant n'est écrasé."), secondary: true),
            Buttons(Escape(Ui.Button(Tr("Annuler"), () => { })), copy));
        panel.Margin = new Thickness(20);
        window.Content = panel;
        window.ShowDialog();
    }

    public static async void Failures(AppModel model, long job)
    {
        var window = Create(Tr("Copies"), 560, 420);
        window.ResizeMode = ResizeMode.CanResize;
        var failures = await model.Load(d => d.CopyFailures(job)) ?? [];
        var retry = Ui.Button(Tr("Réessayer"), () => { model.RetryCopy(job); window.Close(); });
        retry.IsEnabled = failures.Count > 0;
        window.Content = Layout(
            Ui.Text(Tr("%@ fichiers n'ont pas pu être copiés", failures.Count), 16, bold: true),
            FailureList(failures),
            Buttons(retry, Primary(Ui.Button(Tr("Fermer"), window.Close))));
        window.ShowDialog();
    }

    public static ListBox FailureList(IEnumerable<CopyFailure> failures)
    {
        var list = new ListBox();
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        foreach (var failure in failures)
            list.Items.Add(Ui.Column(
                Ui.Text($"{failure.Source}\\{failure.Path.Replace('/', '\\')}"),
                Ui.Text(Tr("vers %@ : %@", failure.Destination, failure.Message), color: Ui.Warning)));
        return list;
    }

    public static void Update(AppModel model)
    {
        if (model.Update is not { } release) return;
        var window = Create(Tr("Mise à jour"), 480, 420);
        var busy = Ui.Text(Tr("Un scan ou une copie est en cours : la mise à jour sera possible à la fin."),
            color: Ui.Warning);
        var progress = Ui.Column(
            new ProgressBar { IsIndeterminate = true }, Ui.Text(Tr("Téléchargement et installation…")));
        progress.Visibility = Visibility.Collapsed;
        var later = Escape(Ui.Button(Tr("Plus tard"), () => { }));
        Button install = null!;
        void Refresh()
        {
            busy.Visibility = model.IsBusy ? Visibility.Visible : Visibility.Collapsed;
            install.IsEnabled = !model.IsBusy && !model.IsUpdating;
        }
        install = Primary(Ui.Button(Tr("Télécharger et mettre à jour"), async () =>
        {
            progress.Visibility = Visibility.Visible;
            install.IsEnabled = later.IsEnabled = false;
            if (await model.InstallUpdate()) window.Close();
        }));
        Refresh();
        model.Changed += Refresh;
        window.Closed += (_, _) => model.Changed -= Refresh;
        window.Closing += (_, e) => e.Cancel = model.IsUpdating && !Application.Current.Dispatcher.HasShutdownStarted;
        window.Content = Layout(
            Ui.Column(
                Ui.Text(Tr("La version %@ est disponible", release.Version), 18, bold: true),
                Ui.Text(Tr("Version installée : %@", Updater.CurrentVersion), secondary: true)),
            new ScrollViewer { Content = Markdown(release.Notes), Margin = new Thickness(0, 10, 0, 0) },
            Ui.Column(busy, progress, Buttons(later, install)));
        window.ShowDialog();
    }

    /// Gras, code et liens : le reste du Markdown de bloc est déjà simplifié.
    private static TextBlock Markdown(string text)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap };
        foreach (var part in Regex.Split(text, @"(\*\*[^*]+\*\*|`[^`]+`|\[[^\]]+\]\(https://[^)\s]+\))"))
        {
            if (part.Length > 4 && part.StartsWith("**") && part.EndsWith("**"))
                block.Inlines.Add(new Bold(new Run(part[2..^2])));
            else if (part.Length > 2 && part[0] == '`' && part[^1] == '`')
                block.Inlines.Add(new Run(part[1..^1]) { FontFamily = new FontFamily("Consolas") });
            else if (Regex.Match(part, @"^\[([^\]]+)\]\((https://[^)\s]+)\)$") is { Success: true } link)
            {
                var anchor = new Hyperlink(new Run(link.Groups[1].Value));
                anchor.Click += (_, _) => Explorer.Open(link.Groups[2].Value);
                block.Inlines.Add(anchor);
            }
            else block.Inlines.Add(new Run(part));
        }
        return block;
    }

    public static void Crash(AppModel model, CrashReport report)
    {
        var window = Create(Tr("Inventaire des disques"), 500, 440);
        var comment = new TextBox();
        var summary = new TextBox
        {
            Text = report.Summary, IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 11,
            TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 10, 0, 10),
        };
        window.Content = Layout(
            Ui.Column(
                Ui.Text(Tr("L'application s'est fermée de façon inattendue"), 18, bold: true),
                Ui.Text(Tr("Le %@. Voici ce qui sera envoyé au développeur, sans aucun nom de vos fichiers.",
                    report.Date.ToString("f")), secondary: true)),
            summary,
            Ui.Column(
                Ui.Text(Tr("Que faisiez-vous à ce moment-là ? (facultatif)"), secondary: true), comment,
                Buttons(Escape(Ui.Button(Tr("Ignorer"), () => { })),
                    Primary(Ui.Button(Tr("Envoyer au dev"), () =>
                    {
                        model.Send(report, comment.Text);
                        window.Close();
                    })))));
        window.ShowDialog();
    }
}
