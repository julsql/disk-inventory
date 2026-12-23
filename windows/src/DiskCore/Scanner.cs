using System.Diagnostics;
using static DiskCore.L10n;

namespace DiskCore;

public record struct ScanProgress()
{
    public int DoneFiles;
    public int TotalFiles;
    public long DoneBytes;
    public long TotalBytes;
    /// Octets réellement lus (hors fichiers inchangés), pour estimer le débit.
    public long ReadBytes;
    public string CurrentPath = "";
    public bool Listing = true;
}

public record struct ScanReport(
    int Files, int Hashed, int Errors, int Corrupted, int Removed, int UnreadableFolders);

public sealed class Scanner(Database database)
{
    private sealed record Known(long Size, double Mtime, string? Hash);

    /// <param name="verify">Relit aussi les fichiers inchangés pour détecter la corruption.</param>
    /// <param name="currentUuid">UUID du volume actuellement présent à la racine.</param>
    public ScanReport Scan(
        Volume volume, bool verify = false, Func<string, string?>? currentUuid = null,
        Action<ScanProgress>? progress = null, CancellationToken token = default)
    {
        currentUuid ??= root => VolumeInfo.Read(root)?.Uuid;
        var (diskId, sequence) = Register(volume);
        try
        {
            var report = Run(volume, diskId, sequence, verify, currentUuid, progress, token);
            SetStatus(diskId, "complet");
            return report;
        }
        catch
        {
            try { SetStatus(diskId, "interrompu"); } catch (DiskException) { }
            throw;
        }
    }

    private (long, long) Register(Volume volume)
    {
        database.Execute("""
            INSERT INTO disks(uuid, name, filesystem, capacity, free, device, status, scan_seq)
            VALUES(?, ?, ?, ?, ?, ?, 'en cours', 1)
            ON CONFLICT(uuid) DO UPDATE SET name=excluded.name, filesystem=excluded.filesystem,
              capacity=excluded.capacity, free=excluded.free, status='en cours',
              scan_seq=scan_seq+1
            """, volume.Uuid, volume.Name, volume.Filesystem, volume.Capacity, volume.Free,
            LocalSource.PathOf(volume.Uuid) == null ? null : LocalSource.Device);
        return database.Query(
            "SELECT id, scan_seq FROM disks WHERE uuid=?", r => (r.Long(0), r.Long(1)), volume.Uuid)[0];
    }

    private void SetStatus(long diskId, string status) => database.Execute(
        "UPDATE disks SET status=?, last_scan_at=? WHERE id=?", status, Database.Now, diskId);

    private ScanReport Run(
        Volume volume, long diskId, long sequence, bool verify, Func<string, string?> currentUuid,
        Action<ScanProgress>? progress, CancellationToken token)
    {
        var state = new ScanProgress();
        progress?.Invoke(state);
        // AppData ne contient que des données d'applications.
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var (entries, unreadable) = Walker.Walk(
            volume.Root,
            string.Equals(volume.Root, home, StringComparison.OrdinalIgnoreCase)
                ? new HashSet<string> { "AppData" } : null,
            token);
        state.Listing = false;
        state.TotalFiles = entries.Count;
        state.TotalBytes = entries.Sum(e => e.Size);

        var known = database.Query(
            "SELECT path, size, mtime, hash FROM files WHERE disk_id=?",
            r => (Path: r.Text(0)!, File: new Known(r.Long(1), r.Real(2) ?? 0, r.Text(3))), diskId)
            .ToDictionary(x => x.Path, x => x.File);

        var report = new ScanReport(entries.Count, 0, 0, 0, 0, unreadable.Count);
        // Les écritures sont groupées : aucun verrou n'est tenu pendant la lecture des fichiers,
        // ce qui permet de scanner plusieurs disques en parallèle.
        var pending = new List<(string Sql, object?[] Values)>();
        var lastFlush = Stopwatch.StartNew();
        var lastReport = Stopwatch.StartNew();
        void Flush()
        {
            database.Transaction(() =>
            {
                foreach (var (sql, values) in pending) database.Execute(sql, values);
            });
            pending.Clear();
            lastFlush.Restart();
        }
        void Report()
        {
            if (lastReport.ElapsedMilliseconds <= 300) return;
            lastReport.Restart();
            progress?.Invoke(state);
        }

        try
        {
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                state.CurrentPath = entry.Path;
                var before = state.DoneBytes;
                var previous = known.GetValueOrDefault(entry.Path);
                var unchanged = previous != null && previous.Size == entry.Size
                    && Math.Abs(previous.Mtime - entry.Mtime) < 1;

                if (unchanged && !verify && previous!.Hash != null)
                    pending.Add(("UPDATE files SET scan_seq=? WHERE disk_id=? AND path=?",
                                 [sequence, diskId, entry.Path]));
                else
                {
                    try
                    {
                        var hash = FileHasher.Sha256(entry.FullPath, token, count =>
                        {
                            state.DoneBytes += count;
                            state.ReadBytes += count;
                            Report();
                        });
                        report.Hashed++;
                        if (unchanged && previous!.Hash is { } old && old != hash)
                        {
                            // Contenu différent sans changement de date : on garde le hash d'origine.
                            report.Corrupted++;
                            pending.Add((
                                "UPDATE files SET corrupted=1, scan_seq=? WHERE disk_id=? AND path=?",
                                [sequence, diskId, entry.Path]));
                        }
                        else pending.Add(Upsert(
                            entry, diskId, sequence, hash, null, MediaMetadata.Read(entry.FullPath)));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        if (currentUuid(volume.Root) != volume.Uuid) throw Unplugged(volume);
                        report.Errors++;
                        pending.Add(Upsert(entry, diskId, sequence, null, error.Message, new()));
                    }
                }
                state.DoneBytes = before + entry.Size;
                state.DoneFiles++;
                if (pending.Count >= 500 || lastFlush.ElapsedMilliseconds > 5000) Flush();
                Report();
            }
        }
        catch
        {
            // Ce qui est déjà lu est conservé pour la reprise.
            try { Flush(); } catch (DiskException) { }
            throw;
        }
        Flush();
        progress?.Invoke(state);

        // Purge des fichiers disparus, seulement si le bon disque est toujours là.
        if (currentUuid(volume.Root) != volume.Uuid) throw Unplugged(volume);
        var condition = "disk_id=? AND scan_seq<?";
        List<object?> values = [diskId, sequence];
        foreach (var folder in unreadable)
        {
            condition += " AND path<>? AND substr(path, 1, length(?))<>?";
            values.AddRange([folder, folder + "/", folder + "/"]);
        }
        report.Removed = (int)database.Query(
            $"SELECT COUNT(*) FROM files WHERE {condition}", r => r.Long(0), [.. values])[0];
        database.Execute($"DELETE FROM files WHERE {condition}", [.. values]);
        database.Execute(
            "UPDATE disks SET unreadable_folders=? WHERE id=?", unreadable.Count, diskId);
        return report;
    }

    private static DiskException Unplugged(Volume volume) =>
        new(Tr("%@ a été débranché pendant le scan.", volume.Name));

    private static (string, object?[]) Upsert(
        Entry entry, long diskId, long sequence, string? hash, string? error, MediaMetadata meta)
    {
        var name = entry.Path[(entry.Path.LastIndexOf('/') + 1)..];
        return ("""
            INSERT OR REPLACE INTO files(disk_id, path, name, ext, size, mtime, ctime, hash,
              hashed_at, error, taken_at, camera, width, height, latitude, longitude, duration,
              codec, scan_seq)
            VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)
            """,
            [diskId, entry.Path, name, TypeFilter.FormatOf(name), entry.Size, entry.Mtime,
             entry.Ctime, hash, hash == null ? null : Database.Now, error, meta.TakenAt,
             meta.Camera, meta.Width, meta.Height, meta.Latitude, meta.Longitude, meta.Duration,
             meta.Codec, sequence]);
    }
}
