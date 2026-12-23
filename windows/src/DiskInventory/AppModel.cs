using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using DiskCore;
using Microsoft.Win32;
using static DiskCore.L10n;

namespace DiskInventory;

public sealed partial class AppModel
{
    public List<Disk> Disks { get; private set; } = [];
    public List<Volume> Volumes { get; private set; } = [];
    /// Dossiers de ce PC déjà inventoriés et toujours présents.
    public List<Volume> Folders { get; private set; } = [];
    public List<UnmountedVolume> Unmounted { get; private set; } = [];
    public Dictionary<string, ScanProgress> Progress { get; } = [];
    public Dictionary<string, DateTime> StartedAt { get; } = [];
    public Dictionary<string, string> Messages { get; } = [];
    public List<CopyJob> Copies { get; private set; } = [];
    public long? RunningCopy { get; private set; }
    public CopyProgress? CopyState { get; private set; }
    public DateTime CopyStarted { get; private set; }
    public HashSet<string> Ejecting { get; } = [];
    public HashSet<string> Mounting { get; } = [];
    public Release? Update { get; private set; }
    public bool IsUpdating { get; private set; }

    /// Les données ont changé : recharger les rapports.
    public event Action? Changed;
    /// L'avancement d'un scan ou d'une copie a changé.
    public event Action? Progressed;

    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, CancellationTokenSource> _scans = [];
    private CancellationTokenSource? _copy;
    private CancellationTokenSource? _unmounted;

    public AppModel(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        // Une copie interrompue par la fermeture de l'app attend une reprise manuelle.
        try
        {
            using var database = new Database();
            foreach (var job in database.CopyJobs().Where(j => j.Status == CopyStatus.Waiting))
                database.SetCopyStatus(job.Id, CopyStatus.Paused);
        }
        catch (Exception error) { ShowError(error.Message); }
        Refresh();
    }

    public bool IsBusy => _scans.Count > 0 || RunningCopy != null;
    public bool IsScanning(string uuid) => _scans.ContainsKey(uuid);

    /// Vrai si un scan ou une copie utilise ce disque.
    public bool IsInUse(string uuid) => IsScanning(uuid) || Copies.Any(
        j => j.Id == RunningCopy && (j.SourceUuid == uuid || j.DestinationUuid == uuid));

    // Les popups passent par la file d'attente : jamais au milieu d'une mise à jour du modèle.
    public void ShowError(string message) =>
        _dispatcher.BeginInvoke(() => Dialogs.Alert(Tr("Erreur"), message));
    public void ShowInfo(string message) =>
        _dispatcher.BeginInvoke(() => Dialogs.Alert(Tr("Information"), message));

    public void Refresh()
    {
        Volumes = VolumeInfo.Mounted();
        try
        {
            using var database = new Database();
            Disks = database.Disks();
            Copies = database.CopyJobs();
            Folders = Disks
                .Where(d => LocalSource.IsOnThisPc(d.Uuid) && Directory.Exists(LocalSource.PathOf(d.Uuid)))
                .Select(d => LocalSource.VolumeFor(LocalSource.PathOf(d.Uuid)!, d.Name))
                .ToList();
        }
        catch (Exception error) { ShowError(error.Message); }
        Mounts.Update(Volumes);
        StartNextCopy();
        Changed?.Invoke();
        RefreshUnmounted();
    }

    /// Regroupe les rafales d'événements : seule la dernière demande interroge Windows.
    private async void RefreshUnmounted()
    {
        _unmounted?.Cancel();
        var token = (_unmounted = new()).Token;
        try
        {
            await Task.Delay(500, token);
            var found = await Task.Run(VolumeInfo.Unmounted, token);
            token.ThrowIfCancellationRequested();
            if (found.SequenceEqual(Unmounted)) return;
            Unmounted = found;
            Changed?.Invoke();
        }
        catch (OperationCanceledException) { }
    }

    public async void Mount(UnmountedVolume volume)
    {
        if (!Mounting.Add(volume.Id)) return;
        Changed?.Invoke();
        try
        {
            await Task.Run(() => { if (OperatingSystem.IsWindows()) VolumeInfo.Mount(volume); });
        }
        catch (Exception error) { ShowError(Tr("Impossible de monter %@ : %@", volume.Name, error.Message)); }
        Mounting.Remove(volume.Id);
        Refresh();
    }

    public async void Eject(Volume volume)
    {
        if (IsInUse(volume.Uuid) || !Ejecting.Add(volume.Uuid)) return;
        Changed?.Invoke();
        try
        {
            await Task.Run(() => { if (OperatingSystem.IsWindows()) VolumeInfo.Eject(volume); });
            ShowInfo(Tr("%@ est éjecté : vous pouvez le débrancher.", volume.Name));
        }
        catch (Exception error) { ShowError(Tr("Impossible d'éjecter %@ : %@", volume.Name, error.Message)); }
        Ejecting.Remove(volume.Uuid);
        Refresh();
    }

    /// Une seule suppression à la fois : chacune compte sur les exemplaires que l'autre garde.
    public bool IsDeleting { get; private set; }

    public async void Trash(DuplicateLocation location, int files, long size)
    {
        if (IsBusy || IsDeleting) return;
        var message = Tr(
            "%@\n%@ fichiers · %@\n\nL'autre exemplaire est vérifié avant la suppression. La place est libérée quand la corbeille est vidée.",
            $"{location.DiskName}/{location.Path}", files, L10n.Size(size));
        if (!Dialogs.Confirm(Tr("Mettre « %@ » à la corbeille ?", location.Path.Split('/')[^1]),
                message, Tr("Mettre à la corbeille"))) return;
        IsDeleting = true;
        Changed?.Invoke();
        var roots = Volumes.Concat(Folders).DistinctBy(v => v.Uuid).ToDictionary(v => v.Uuid, v => v.Root);
        await Load(database =>
        {
            database.Delete(location.DiskUuid, location.Path, roots,
                target => _dispatcher.Invoke(() => RecycleBin.Send(target)));
            return location;
        });
        IsDeleting = false;
        Refresh();
    }

    public async Task<T?> Load<T>(Func<Database, T> work) where T : class
    {
        try
        {
            return await Task.Run(() =>
            {
                using var database = new Database();
                return work(database);
            });
        }
        catch (Exception error)
        {
            ShowError(error.Message);
            return null;
        }
    }

    public void ChooseFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = Tr("Dossier de ce PC à inventorier"),
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            LocalSource.Validate(
                dialog.FolderName, Disks.Select(d => d.Uuid), Volumes.Select(v => v.Root));
        }
        catch (Exception error)
        {
            ShowError(error.Message);
            return;
        }
        var folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(dialog.FolderName));
        Scan(LocalSource.VolumeFor(dialog.FolderName, $"{Environment.MachineName} · {folder}"), false);
        // Le scan enregistre l'entrée dès son démarrage.
        _ = Task.Delay(1000).ContinueWith(_ => _dispatcher.BeginInvoke(Refresh));
    }

    public void Scan(Volume volume, bool verify)
    {
        var id = volume.Uuid;
        if (_scans.ContainsKey(id)) return;
        var cancellation = new CancellationTokenSource();
        _scans[id] = cancellation;
        Progress[id] = new ScanProgress();
        StartedAt[id] = DateTime.Now;
        Messages.Remove(id);
        Changed?.Invoke();
        Task.Run(() =>
        {
            string message;
            using var awake = new KeepAwake();
            try
            {
                using var database = new Database();
                var report = new Scanner(database).Scan(
                    volume, verify, root => LocalSource.CurrentUuid(root, id),
                    value => _dispatcher.BeginInvoke(() =>
                    {
                        if (!_scans.ContainsKey(id)) return;
                        Progress[id] = value;
                        Progressed?.Invoke();
                    }), cancellation.Token);
                message = Tr("Terminé : %@ fichiers, %@ lus, %@ erreurs, %@ corrompus, %@ disparus",
                    report.Files, report.Hashed, report.Errors, report.Corrupted, report.Removed);
            }
            catch (OperationCanceledException) { message = Tr("Scan interrompu. Relancer pour reprendre."); }
            catch (Exception error) { message = Tr("Échec : %@", error.Message); }
            _dispatcher.BeginInvoke(() =>
            {
                _scans.Remove(id);
                Progress.Remove(id);
                Messages[id] = message;
                Refresh();
            });
        });
    }

    public void Cancel(string uuid) => _scans.GetValueOrDefault(uuid)?.Cancel();

    public void Forget(Disk disk) => Change(database => database.Forget(disk.Id));

    // Copies

    public void Copy(IEnumerable<FileRow> rows, Volume destination, string folder, bool skipExisting) =>
        Change(database =>
        {
            foreach (var files in rows.GroupBy(r => r.DiskUuid))
                database.CreateCopy([.. files], destination, folder, skipExisting);
        });

    public void PauseCopy(long id)
    {
        if (RunningCopy == id) _copy?.Cancel();
        Change(database => database.SetCopyStatus(id, CopyStatus.Paused));
    }

    public void ResumeCopy(long id) => Change(d => d.SetCopyStatus(id, CopyStatus.Waiting));
    public void RetryCopy(long id) => Change(d => d.RetryCopy(id));
    public void DeleteCopy(long id) => Change(d => d.DeleteCopy(id));

    private void Change(Action<Database> change)
    {
        try
        {
            using var database = new Database();
            change(database);
        }
        catch (Exception error) { ShowError(error.Message); }
        Refresh();
    }

    /// Une seule copie à la fois ; reprend seule quand les disques sont rebranchés.
    private void StartNextCopy()
    {
        if (_copy != null) return;
        Volume? Find(string uuid) => Volumes.Concat(Folders).FirstOrDefault(v => v.Uuid == uuid);
        var next = Enumerable.Reverse(Copies)
            .Where(j => j.Status is CopyStatus.Waiting or CopyStatus.Disconnected)
            .Select(j => (Job: j, Source: Find(j.SourceUuid), Destination: Find(j.DestinationUuid)))
            .FirstOrDefault(x => x.Source != null && x.Destination != null);
        if (next.Job is not { } job) return;
        var (source, destination) = (next.Source!, next.Destination!);
        var cancellation = _copy = new CancellationTokenSource();
        RunningCopy = job.Id;
        CopyStarted = DateTime.Now;
        Task.Run(() =>
        {
            CopyStatus? status = null;
            string? message = null;
            using var awake = new KeepAwake();
            try
            {
                using var database = new Database();
                new Copier(database).Run(
                    job, source, destination,
                    root => LocalSource.CurrentUuid(
                        root, root == source.Root ? source.Uuid : destination.Uuid),
                    value => _dispatcher.BeginInvoke(() =>
                    {
                        if (RunningCopy != job.Id) return;
                        CopyState = value;
                        Progressed?.Invoke();
                    }), cancellation.Token);
            }
            catch (OperationCanceledException) { }
            catch (CopyDisconnectedException error)
            {
                status = CopyStatus.Disconnected;
                message = error.Message + Tr(" Elle reprendra au rebranchement.");
            }
            catch (Exception error)
            {
                status = CopyStatus.Paused;
                message = error.Message;
            }
            _dispatcher.BeginInvoke(() => FinishCopy(job.Id, status, message));
        });
    }

    private void FinishCopy(long id, CopyStatus? status, string? message)
    {
        _copy = null;
        RunningCopy = null;
        CopyState = null;
        try
        {
            using var database = new Database();
            if (status is { } value) database.SetCopyStatus(id, value);
            if (database.CopyJobs().Any(j => j.Id == id && j.Status == CopyStatus.Done)
                && database.CopyFailures(id).Count > 0)
                _dispatcher.BeginInvoke(() => Dialogs.Failures(this, id));
        }
        catch (Exception error) { ShowError(error.Message); }
        if (message != null) ShowInfo(message);
        Refresh();
    }

    /// null si le disque n'est pas branché.
    public string? PathFor(string uuid, string relative)
    {
        var root = Volumes.Concat(Folders).FirstOrDefault(v => v.Uuid == uuid)?.Root;
        return root == null ? null : PathResolver.Resolve(root, relative);
    }

    /// Montre les fichiers dans l'Explorateur, sélectionnés, sans les ouvrir.
    public void Reveal(IReadOnlyList<string> paths)
    {
        var found = paths.Where(Path.Exists).ToList();
        if (paths.FirstOrDefault(p => !found.Contains(p)) is { } missing)
            ShowError(Tr("Introuvable : %@. Le fichier a peut-être été déplacé.", missing));
        if (found.Count > 0) Explorer.Reveal(found);
    }

    private static string InventoryName => Tr("Inventaire %@ %@.%@",
        Environment.MachineName, DateTime.Now.ToString("yyyy-MM-dd"), Database.ExportExtension);

    private static string InventoryFilter => $"{Tr("Inventaire des disques")}|*.{Database.ExportExtension}";

    private Task Export(string path) =>
        Load(database => { database.Export(path); return path; });

    public async void ExportInventory()
    {
        var dialog = new SaveFileDialog { FileName = InventoryName, Filter = InventoryFilter };
        if (dialog.ShowDialog() == true) await Export(dialog.FileName);
    }

    /// Partage Windows (à proximité, mail…), équivalent d'AirDrop.
    public async void ShareInventory()
    {
        var path = Path.Combine(Path.GetTempPath(), InventoryName);
        if (await Load(database => { database.Export(path); return path; }) == null) return;
        try { await Sharing.Share(path, InventoryName); }
        catch (Exception error) { ShowError(error.Message); }
    }

    public void ChooseInventory()
    {
        var dialog = new OpenFileDialog { Filter = InventoryFilter };
        if (dialog.ShowDialog() == true) ImportInventory(dialog.FileName);
    }

    public async void ImportInventory(string path)
    {
        var busy = _scans.Keys.ToHashSet();
        if (await Load(database => database.Import(path, busy)) is not { } report) return;
        var lines = new[]
            {
                (Tr("Ajoutés"), report.Added), (Tr("Mis à jour"), report.Updated),
                (Tr("Conservés tels quels"), report.Skipped),
            }
            .Where(l => l.Item2.Count > 0)
            .Select(l => $"{l.Item1} : {string.Join(", ", l.Item2)}");
        var text = string.Join("\n", lines);
        ShowInfo(text.Length == 0 ? Tr("Aucun disque dans ce fichier.") : text);
        Refresh();
    }

    public void ExportCsv(IReadOnlyList<FileRow> rows)
    {
        var dialog = new SaveFileDialog { FileName = "inventaire.csv", Filter = "CSV|*.csv" };
        if (dialog.ShowDialog() != true) return;
        // Avec BOM, pour qu'Excel lise les accents.
        try { File.WriteAllText(dialog.FileName, Summary.Csv(rows), System.Text.Encoding.UTF8); }
        catch (Exception error) { ShowError(error.Message); }
    }

    /// <param name="silent">Au lancement, ne rien dire s'il n'y a rien de neuf.</param>
    public async Task CheckForUpdate(bool silent)
    {
        try
        {
            var release = await Updater.FetchLatest();
            if (release != null && Release.IsNewer(release.Version, Updater.CurrentVersion))
            {
                Update = release;
                Changed?.Invoke();
                Dialogs.Update(this);
            }
            else if (!silent) ShowInfo(Tr("Vous avez la dernière version (%@).", Updater.CurrentVersion));
        }
        catch (Exception error)
        {
            if (!silent) ShowError(error.Message);
        }
    }

    /// Renvoie false si le popup doit rester ouvert.
    public async Task<bool> InstallUpdate()
    {
        if (Update is not { } update || IsUpdating || IsBusy) return false;
        // Un build non installé ne se remplace pas : téléchargement manuel.
        if (!Updater.IsInstalled)
        {
            Explorer.Open(update.Page.ToString());
            return true;
        }
        IsUpdating = true;
        try { await Updater.Install(update); }
        catch (Exception error) { ShowError(error.Message); }
        IsUpdating = false;
        return true;
    }

    private static readonly Uri CrashEndpoint = new("https://grafana.julsql.fr/crash-report");

    /// Envoie le rapport au collecteur, qui déclenche l'alerte mail de Grafana.
    public async void Send(CrashReport report, string comment)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            using var response = await client.PostAsJsonAsync(CrashEndpoint, report.Payload(comment));
            if ((int)response.StatusCode != 204)
                throw new DiskException(Tr("Le serveur a répondu %@.", (int)response.StatusCode));
            ShowInfo(Tr("Rapport envoyé. Merci !"));
        }
        catch (Exception error)
        {
            Ui.CopyText(report.Summary);
            ShowError(Tr("Envoi impossible : %@\nLe rapport est copié dans le presse-papiers.", error.Message));
        }
    }

    /// Empêche la mise en veille pendant un travail (sur le fil qui l'exécute).
    private sealed partial class KeepAwake : IDisposable
    {
        private const uint Continuous = 0x80000000, SystemRequired = 0x00000001;

        public KeepAwake() => SetThreadExecutionState(Continuous | SystemRequired);
        public void Dispose() => SetThreadExecutionState(Continuous);

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint state);
    }
}
