using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using static DiskCore.L10n;

namespace DiskCore;

public enum CopyStatus { Waiting, Paused, Disconnected, Done }

public sealed record CopyJob(
    long Id, string SourceUuid, string SourceName, string DestinationUuid, string DestinationName,
    /// Dossier créé à la racine de la destination (vide : la racine).
    string Folder, bool SkipExisting, CopyStatus Status, int Total, long TotalBytes, int Copied,
    int Skipped, int Failed, long DoneBytes)
{
    public int Pending => Total - Copied - Skipped - Failed;

    /// Valeurs enregistrées en base, communes avec l'app Mac.
    public static string Name(CopyStatus status) => status switch
    {
        CopyStatus.Waiting => "en attente",
        CopyStatus.Paused => "en pause",
        CopyStatus.Disconnected => "disque débranché",
        _ => "terminée",
    };

    public static CopyStatus Parse(string? name) =>
        Enum.GetValues<CopyStatus>().Cast<CopyStatus?>().FirstOrDefault(s => Name(s!.Value) == name)
        ?? CopyStatus.Paused;
}

public sealed record CopyFailure(
    long Id, long JobId, string Source, string Destination, string Path, string Message);

public record struct CopyProgress()
{
    public int DoneFiles;
    public int TotalFiles;
    public long DoneBytes;
    public long TotalBytes;
    /// Octets écrits depuis le lancement, pour estimer le débit.
    public long WrittenBytes;
    public string CurrentPath = "";
    public bool Verifying;
}

public sealed class CopyDisconnectedException(string disk)
    : DiskException(Tr("%@ a été débranché pendant la copie.", disk));

public sealed partial class Database
{
    /// Crée une copie à partir de fichiers d'un même disque source.
    public long CreateCopy(
        IReadOnlyList<FileRow> rows, Volume destination, string folder, bool skipExisting)
    {
        if (rows.Count == 0 || rows.Any(r => r.DiskUuid != rows[0].DiskUuid)
            || rows[0].DiskUuid == destination.Uuid)
            throw new DiskException(Tr("La copie doit aller d'un disque vers un autre."));
        var source = rows[0];
        long id = 0;
        Transaction(() =>
        {
            Execute("""
                INSERT INTO copy_jobs(source_uuid, source_name, dest_uuid, dest_name, folder,
                  skip_existing, status, created_at) VALUES(?,?,?,?,?,?,?,?)
                """, source.DiskUuid, source.DiskName, destination.Uuid, destination.Name,
                folder.Replace('\\', '/').Trim('/', ' '), skipExisting ? 1 : 0,
                CopyJob.Name(CopyStatus.Waiting), Now);
            id = Query("SELECT last_insert_rowid()", r => r.Long(0))[0];
            foreach (var row in rows)
                Execute("INSERT OR IGNORE INTO copy_items(job_id, path, size, hash) VALUES(?,?,?,?)",
                    id, row.Path, row.Size, row.Hash.Length == 0 ? null : row.Hash);
        });
        return id;
    }

    public List<CopyJob> CopyJobs() => Query("""
        SELECT j.id, j.source_uuid, j.source_name, j.dest_uuid, j.dest_name, j.folder,
          j.skip_existing, j.status, COUNT(i.id), TOTAL(i.size),
          TOTAL(i.status='copié'), TOTAL(i.status='ignoré'), TOTAL(i.status='échec'),
          TOTAL(CASE WHEN i.status<>'attente' THEN i.size END)
        FROM copy_jobs j LEFT JOIN copy_items i ON i.job_id=j.id
        GROUP BY j.id ORDER BY j.created_at DESC
        """, r => new CopyJob(
            r.Long(0), r.Text(1)!, r.Text(2)!, r.Text(3)!, r.Text(4)!, r.Text(5) ?? "",
            r.Long(6) == 1, CopyJob.Parse(r.Text(7)), (int)r.Long(8), r.Long(9), (int)r.Long(10),
            (int)r.Long(11), (int)r.Long(12), r.Long(13)));

    public List<CopyFailure> CopyFailures(long? job = null) => Query("""
        SELECT i.id, j.id, j.source_name, j.dest_name, i.path, i.message
        FROM copy_items i JOIN copy_jobs j ON j.id=i.job_id
        WHERE i.status='échec' AND (? IS NULL OR j.id=?) ORDER BY j.created_at DESC, i.path
        """, r => new CopyFailure(
            r.Long(0), r.Long(1), r.Text(2)!, r.Text(3)!, r.Text(4)!, r.Text(5) ?? ""), job, job);

    public void SetCopyStatus(long job, CopyStatus status) =>
        Execute("UPDATE copy_jobs SET status=? WHERE id=?", CopyJob.Name(status), job);

    public void RetryCopy(long job)
    {
        Execute("UPDATE copy_items SET status='attente', message=NULL WHERE job_id=? AND status='échec'", job);
        SetCopyStatus(job, CopyStatus.Waiting);
    }

    public void DeleteCopy(long job) => Execute("DELETE FROM copy_jobs WHERE id=?", job);
}

/// Copie fichier par fichier, reprenable à l'octet près. Ne modifie jamais la source et
/// n'écrase aucun fichier de la destination.
public sealed class Copier(Database database)
{
    private sealed record Item(long Id, string Path, long Size, string? Hash);

    internal static string PartialName(string path) =>
        Exclusions.PartialPrefix
        + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)).AsSpan(0, 8));

    public void Run(
        CopyJob job, Volume source, Volume destination, Func<string, string?>? currentUuid = null,
        Action<CopyProgress>? progress = null, CancellationToken token = default)
    {
        currentUuid ??= root => VolumeInfo.Read(root)?.Uuid;
        void CheckDisks()
        {
            if (currentUuid(source.Root) != job.SourceUuid)
                throw new CopyDisconnectedException(job.SourceName);
            if (currentUuid(destination.Root) != job.DestinationUuid)
                throw new CopyDisconnectedException(job.DestinationName);
        }
        var items = database.Query(
            "SELECT id, path, size, hash FROM copy_items WHERE job_id=? AND status='attente' ORDER BY path",
            r => new Item(r.Long(0), r.Text(1)!, r.Long(2), r.Text(3)), job.Id);
        var state = new CopyProgress
        {
            TotalFiles = job.Total, TotalBytes = job.TotalBytes,
            DoneFiles = job.Total - items.Count, DoneBytes = job.DoneBytes,
        };

        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            CheckDisks();
            state.CurrentPath = item.Path;
            state.Verifying = false;
            progress?.Invoke(state);
            var before = state.DoneBytes;
            var status = "copié";
            string? message = null;
            try
            {
                message = Copy(item, job, source, destination, ref state, progress, token);
                if (message != null) status = "ignoré";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or DiskException)
            {
                // Une erreur due à un débranchement ne condamne pas le fichier.
                CheckDisks();
                status = "échec";
                message = error.Message;
            }
            database.Execute(
                "UPDATE copy_items SET status=?, message=? WHERE id=?", status, message, item.Id);
            state.DoneBytes = before + item.Size;
            state.DoneFiles++;
            progress?.Invoke(state);
        }
        database.SetCopyStatus(job.Id, CopyStatus.Done);
    }

    /// Renvoie null si le fichier a été copié, sinon la raison pour laquelle il est ignoré.
    private string? Copy(
        Item item, CopyJob job, Volume source, Volume destination, ref CopyProgress state,
        Action<CopyProgress>? progress, CancellationToken token)
    {
        var origin = PathResolver.Resolve(source.Root, item.Path);
        var relative = job.Folder.Length == 0 ? item.Path : $"{job.Folder}/{item.Path}";
        var target = PathResolver.Resolve(destination.Root, relative);
        if (new FileInfo(origin).Length != item.Size)
            throw new DiskException(Tr("Fichier modifié depuis le scan : rescanner."));

        if (job.SkipExisting && item.Hash != null && item.Size > 0
            && Existing(item.Hash, destination) is { } other)
            return Tr("Déjà présent : %@", other);
        if (File.Exists(target) || Directory.Exists(target))
        {
            var found = item.Hash ?? FileHasher.Sha256(origin, token);
            if (!File.Exists(target) || FileHasher.Sha256(target, token) != found)
                throw new DiskException(Tr("Un fichier différent porte déjà ce nom sur la destination."));
            Record(item, relative, found, job, destination);
            return Tr("Déjà présent au même emplacement");
        }

        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var partial = Path.Combine(directory, PartialName(item.Path));
        var offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (offset > item.Size) offset = 0;
        if (FreeSpace(directory) < item.Size - offset)
            throw new DiskException(Tr("Espace insuffisant sur la destination."));

        var expected = item.Hash ?? FileHasher.Sha256(origin, token);
        var before = state.DoneBytes;
        while (true)
        {
            state.DoneBytes = before + offset;
            Transfer(origin, partial, offset, ref state, progress, token);
            state.Verifying = true;
            progress?.Invoke(state);
            if (FileHasher.Sha256(partial, token) == expected) break;
            File.Delete(partial);
            // Un morceau repris peut être abîmé : on recommence une fois depuis le début.
            if (offset == 0)
                throw new DiskException(Tr("La copie relue diffère de l'original (modifié ou mal lu)."));
            offset = 0;
            state.Verifying = false;
        }
        KeepMetadata(origin, partial);
        File.Move(partial, target);
        Record(item, relative, expected, job, destination);
        return null;
    }

    private static long FreeSpace(string directory)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(directory))!).AvailableFreeSpace; }
        // Partage réseau sans lettre : l'écriture échouera d'elle-même s'il est plein.
        catch (ArgumentException) { return long.MaxValue; }
    }

    /// Dates et attributs ; sans effet bloquant.
    private static void KeepMetadata(string origin, string copy)
    {
        try
        {
            File.SetCreationTimeUtc(copy, File.GetCreationTimeUtc(origin));
            File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(origin));
            File.SetAttributes(copy, File.GetAttributes(origin));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void Transfer(
        string origin, string partial, long offset, ref CopyProgress state,
        Action<CopyProgress>? progress, CancellationToken token)
    {
        using var input = new FileStream(origin, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        using var output = new FileStream(partial, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1);
        output.SetLength(offset);
        output.Position = offset;
        input.Position = offset;
        var buffer = new byte[FileHasher.ChunkSize];
        var lastReport = Stopwatch.StartNew();
        int count;
        while ((count = input.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            output.Write(buffer, 0, count);
            state.DoneBytes += count;
            state.WrittenBytes += count;
            if (lastReport.ElapsedMilliseconds > 300)
            {
                lastReport.Restart();
                progress?.Invoke(state);
            }
        }
        output.Flush(flushToDisk: true);
    }

    /// Chemin d'un fichier de même contenu déjà sur la destination, s'il y est toujours.
    private string? Existing(string hash, Volume destination) =>
        database.Query(
            "SELECT f.path FROM files f JOIN disks d ON d.id=f.disk_id WHERE d.uuid=? AND f.hash=?",
            r => r.Text(0)!, destination.Uuid, hash)
            .FirstOrDefault(p => File.Exists(PathResolver.Resolve(destination.Root, p)));

    /// Ajoute la copie à l'inventaire : la redondance est à jour sans rescanner.
    private void Record(Item item, string path, string hash, CopyJob job, Volume destination)
    {
        database.Execute("""
            INSERT INTO disks(uuid, name, filesystem, capacity, free, status)
            VALUES(?, ?, ?, ?, ?, 'partiel') ON CONFLICT(uuid) DO NOTHING
            """, destination.Uuid, destination.Name, destination.Filesystem, destination.Capacity,
            destination.Free);
        var name = path[(path.LastIndexOf('/') + 1)..];
        database.Execute("""
            INSERT OR REPLACE INTO files(disk_id, path, name, ext, size, mtime, ctime, hash,
              hashed_at, taken_at, camera, width, height, latitude, longitude, duration, codec,
              scan_seq)
            SELECT d.id, ?, ?, ?, f.size, f.mtime, f.ctime, ?, ?, f.taken_at, f.camera, f.width,
              f.height, f.latitude, f.longitude, f.duration, f.codec, d.scan_seq
            FROM files f JOIN disks s ON s.id=f.disk_id JOIN disks d ON d.uuid=?
            WHERE s.uuid=? AND f.path=?
            """, path, name, TypeFilter.FormatOf(name), hash, Database.Now, destination.Uuid,
            job.SourceUuid, item.Path);
    }
}
