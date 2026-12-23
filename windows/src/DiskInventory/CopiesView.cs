using System.Windows;
using System.Windows.Controls;
using DiskCore;
using static DiskCore.L10n;

namespace DiskInventory;

public sealed class CopiesView : ModelView
{
    private readonly StackPanel _cards = new() { Margin = new Thickness(16) };
    private Action? _progress;

    public CopiesView(AppModel model) : base(model) => Content = new ScrollViewer { Content = _cards };

    protected override void OnChanged()
    {
        _cards.Children.Clear();
        _progress = null;
        if (Model.Copies.Count == 0)
        {
            _cards.Children.Add(Ui.Text(Tr("Aucune copie"), 18, bold: true));
            _cards.Children.Add(Ui.Text(
                Tr("Sélectionnez des fichiers ou des dossiers dans une liste, puis « Copier vers… »."),
                secondary: true));
        }
        foreach (var job in Model.Copies) Card(job);
    }

    protected override void OnProgressed() => _progress?.Invoke();

    private void Card(CopyJob job)
    {
        var running = Model.RunningCopy == job.Id;
        var buttons = new List<UIElement>();
        if (running || job.Status == CopyStatus.Waiting)
            buttons.Add(Ui.Button(Tr("Pause"), () => Model.PauseCopy(job.Id), "\uE769", Tr("Mettre en pause")));
        else if (job.Pending > 0)
            buttons.Add(Ui.Button(Tr("Reprendre"), () => Model.ResumeCopy(job.Id), "\uE768"));
        if (job.Failed > 0 && !running)
            buttons.Add(Ui.Button(Tr("Réessayer les échecs"), () => Model.RetryCopy(job.Id), "\uE72C"));
        if (!running)
            buttons.Add(Ui.Button(Tr("Retirer"), () => Model.DeleteCopy(job.Id), "\uE74D",
                Tr("Retirer de la liste (les fichiers copiés restent)")));

        var folder = job.Folder.Length == 0 ? "" : $" / {job.Folder}";
        var title = Ui.Text($"{job.SourceName} → {job.DestinationName}{folder}", 14, bold: true, wrap: false);
        var bar = Ui.Bar(job.DoneBytes, job.TotalBytes);
        var status = Ui.Text("");
        var card = Ui.Column(Ui.Split(title, [.. buttons]), bar, status);
        var current = Ui.Text("", 11, wrap: false);
        if (running) card.Children.Add(current);
        if (job.Failed > 0)
        {
            var failed = Ui.Button(Tr("%@ fichiers non copiés", job.Failed), () => Dialogs.Failures(Model, job.Id));
            failed.Foreground = Ui.Warning;
            failed.HorizontalAlignment = HorizontalAlignment.Left;
            card.Children.Add(failed);
        }
        _cards.Children.Add(Ui.Card(card));

        void Update()
        {
            var progress = running ? Model.CopyState : null;
            var done = progress?.DoneBytes ?? job.DoneBytes;
            bar.Value = Math.Min(done, job.TotalBytes);
            var text = Tr("%@/%@ fichiers · %@ / %@", progress?.DoneFiles ?? job.Total - job.Pending,
                job.Total, Size(done), Size(job.TotalBytes));
            if (progress is { } live)
            {
                var speed = live.WrittenBytes / Math.Max((DateTime.Now - Model.CopyStarted).TotalSeconds, 1);
                if (speed > 1_000_000)
                    text += Tr(" · %@/s · reste %@", Size((long)speed),
                        DisksView.Duration(Math.Max(job.TotalBytes - live.DoneBytes, 0) / speed));
                current.Text = (live.Verifying ? Tr("Vérification : ") : "") + live.CurrentPath;
                current.ToolTip = live.CurrentPath;
            }
            else text += $" · {Tr(CopyJob.Name(job.Status))}";
            if (job.Skipped > 0) text += Tr(" · %@ déjà présents", job.Skipped);
            status.Text = text;
        }
        if (running) _progress = Update;
        Update();
    }
}
