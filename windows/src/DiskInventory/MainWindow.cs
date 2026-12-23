using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DiskCore;
using static DiskCore.L10n;

namespace DiskInventory;

public sealed class MainWindow : Window
{
    private const int DeviceChange = 0x0219;
    private readonly DispatcherTimer _devices;
    internal ListBox Sections { get; }

    public MainWindow(AppModel model)
    {
        Title = Tr("Inventaire des disques");
        Icon = new BitmapImage(new Uri("pack://application:,,,/app.ico"));
        (Width, Height, MinWidth, MinHeight) = (1150, 750, 440, 320);

        (string Title, string Glyph, Func<FrameworkElement> View)[] sections =
        [
            (Tr("Disques"), "\uEDA2", () => new DisksView(model)),
            (Tr("Tous les fichiers"), "\uE8FD", () => ReportViews.AllFiles(model)),
            (Tr("Comparer"), "\uE8AB", () => ReportViews.Compare(model)),
            (Tr("Non copiés"), "\uEA18", () => ReportViews.Unprotected(model)),
            (Tr("Doublons"), "\uE8C8", () => new DuplicatesView(model)),
            (Tr("Copies"), "\uE77F", () => new CopiesView(model)),
            (Tr("Recherche"), "\uE721", () => ReportViews.Search(model)),
            (Tr("Statistiques"), "\uE9D2", () => new StatsView(model)),
            (Tr("Problèmes"), "\uE7BA", () => ReportViews.Problems(model)),
        ];

        var content = new ContentControl();
        var menu = new ListBox { BorderThickness = new Thickness(0), Background = null };
        foreach (var section in sections)
        {
            var label = Ui.Text(section.Title, wrap: false);
            label.Margin = new Thickness(10, 0, 0, 0);
            menu.Items.Add(new ListBoxItem
            {
                Content = Ui.Row(Ui.Icon(section.Glyph), label), Padding = new Thickness(10, 8, 10, 8),
            });
        }
        menu.SelectionChanged += (_, _) => content.Content = sections[menu.SelectedIndex].View();
        menu.SelectedIndex = 0;
        Sections = menu;

        var upgrade = Ui.Button("", () => Dialogs.Update(model));
        upgrade.Visibility = Visibility.Collapsed;
        var check = Ui.Button(Tr("Rechercher les mises à jour…"), async () => await model.CheckForUpdate(false),
            "\uE895");
        check.HorizontalAlignment = HorizontalAlignment.Left;
        var footer = Ui.Column(upgrade, check);
        footer.Margin = new Thickness(8);
        model.Changed += () =>
        {
            if (model.Update is not { } update) return;
            upgrade.Content = Tr("Passer en %@", update.Version);
            upgrade.Visibility = Visibility.Visible;
        };

        var sidebar = new DockPanel { Width = 190 };
        DockPanel.SetDock(footer, Dock.Bottom);
        sidebar.Children.Add(footer);
        sidebar.Children.Add(menu);
        var layout = new DockPanel();
        var bar = LanguageMenu(model);
        DockPanel.SetDock(bar, Dock.Top);
        layout.Children.Add(bar);
        DockPanel.SetDock(sidebar, Dock.Left);
        layout.Children.Add(sidebar);
        layout.Children.Add(content);
        Content = layout;
        SizeChanged += (_, _) => sidebar.Width = ActualWidth < 700 ? 140 : 190;

        // Windows envoie les branchements en rafale.
        _devices = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _devices.Tick += (_, _) => { _devices.Stop(); model.Refresh(); };
        SourceInitialized += (_, _) =>
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!.AddHook(Hook);

        // Refuse la fermeture pendant un travail.
        Closing += (_, e) =>
        {
            if (!model.IsBusy) return;
            e.Cancel = true;
            Dialogs.Alert(Tr("Un scan ou une copie est en cours"), Tr(
                "Impossible de fermer l'application. Attendez la fin, ou arrêtez le scan (« Arrêter ») ou mettez la copie en pause avant de quitter."));
        };
    }

    /// Vrai quand l'app doit se relancer après sa fermeture.
    internal bool Restart { get; private set; }

    // Titre bilingue : il doit se trouver même sans comprendre la langue affichée.
    private Menu LanguageMenu(AppModel model)
    {
        var root = new MenuItem { Header = "Langue / Language" };
        foreach (var (language, title) in new[]
        {
            (AppLanguage.System, "Automatique / System"), (AppLanguage.Fr, "Français"),
            (AppLanguage.En, "English"),
        })
        {
            var item = new MenuItem { Header = title, IsChecked = LanguageSetting.Current() == language };
            item.Click += (_, _) =>
            {
                if (LanguageSetting.Current() == language) return;
                LanguageSetting.Save(language);
                foreach (MenuItem other in root.Items) other.IsChecked = other == item;
                if (model.IsBusy)
                {
                    Dialogs.Alert(title, Tr("La langue sera appliquée au prochain lancement."));
                    return;
                }
                Restart = true;
                Close();
            };
            root.Items.Add(item);
        }
        var menu = new Menu();
        menu.Items.Add(root);
        return menu;
    }

    private IntPtr Hook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == DeviceChange)
        {
            _devices.Stop();
            _devices.Start();
        }
        return IntPtr.Zero;
    }
}

/// Vue abonnée au modèle tant qu'elle est affichée.
public abstract class ModelView : UserControl
{
    protected AppModel Model { get; }

    protected ModelView(AppModel model)
    {
        Model = model;
        Loaded += (_, _) =>
        {
            Unsubscribe();
            model.Changed += OnChanged;
            model.Progressed += OnProgressed;
            OnChanged();
        };
        Unloaded += (_, _) => Unsubscribe();
    }

    private void Unsubscribe()
    {
        Model.Changed -= OnChanged;
        Model.Progressed -= OnProgressed;
    }

    protected abstract void OnChanged();
    protected virtual void OnProgressed() { }
}
