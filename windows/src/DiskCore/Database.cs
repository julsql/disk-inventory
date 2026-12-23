using System.Text;
using Microsoft.Data.Sqlite;
using static DiskCore.L10n;

namespace DiskCore;

/// Même schéma que l'app Mac : les fichiers `.inventaire` s'échangent entre les deux.
/// Une instance ne doit être utilisée que par une tâche à la fois.
public sealed partial class Database : IDisposable
{
    private readonly SqliteConnection _connection;

    public static string DefaultPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DiskInventory", "inventory.sqlite");

    public Database(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        _connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _connection.Open();
        Execute("PRAGMA busy_timeout=30000");
        Execute("PRAGMA journal_mode=WAL");
        Execute("PRAGMA foreign_keys=ON");
        Migrate();
    }

    public void Dispose() => _connection.Dispose();

    private void Migrate()
    {
        Execute("""
            CREATE TABLE IF NOT EXISTS disks(
              id INTEGER PRIMARY KEY,
              uuid TEXT NOT NULL UNIQUE,
              name TEXT NOT NULL,
              filesystem TEXT,
              capacity INTEGER,
              free INTEGER,
              last_scan_at REAL,
              status TEXT,
              scan_seq INTEGER NOT NULL DEFAULT 0,
              unreadable_folders INTEGER NOT NULL DEFAULT 0)
            """);
        Execute("""
            CREATE TABLE IF NOT EXISTS files(
              id INTEGER PRIMARY KEY,
              disk_id INTEGER NOT NULL REFERENCES disks(id) ON DELETE CASCADE,
              path TEXT NOT NULL,
              name TEXT NOT NULL,
              ext TEXT NOT NULL,
              size INTEGER NOT NULL,
              mtime REAL NOT NULL,
              ctime REAL,
              hash TEXT,
              hashed_at REAL,
              error TEXT,
              corrupted INTEGER NOT NULL DEFAULT 0,
              taken_at TEXT,
              camera TEXT,
              width INTEGER,
              height INTEGER,
              latitude REAL,
              longitude REAL,
              duration REAL,
              codec TEXT,
              scan_seq INTEGER NOT NULL,
              UNIQUE(disk_id, path))
            """);
        Execute("CREATE INDEX IF NOT EXISTS files_hash ON files(hash, disk_id)");
        // Support physique, quand plusieurs entrées le partagent (dossiers d'un même PC).
        if (!Query("PRAGMA table_info(disks)", r => r.Text(1)).Contains("device"))
            Execute("ALTER TABLE disks ADD COLUMN device TEXT");
        Execute("""
            CREATE TABLE IF NOT EXISTS copy_jobs(
              id INTEGER PRIMARY KEY,
              source_uuid TEXT NOT NULL,
              source_name TEXT NOT NULL,
              dest_uuid TEXT NOT NULL,
              dest_name TEXT NOT NULL,
              folder TEXT NOT NULL,
              skip_existing INTEGER NOT NULL,
              status TEXT NOT NULL,
              created_at REAL NOT NULL)
            """);
        Execute("""
            CREATE TABLE IF NOT EXISTS copy_items(
              id INTEGER PRIMARY KEY,
              job_id INTEGER NOT NULL REFERENCES copy_jobs(id) ON DELETE CASCADE,
              path TEXT NOT NULL,
              size INTEGER NOT NULL,
              hash TEXT,
              status TEXT NOT NULL DEFAULT 'attente',
              message TEXT,
              UNIQUE(job_id, path))
            """);
    }

    public void Execute(string sql, params object?[] values) => Query(sql, _ => 0, values);

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params object?[] values)
    {
        try
        {
            using var command = _connection.CreateCommand();
            // `?` anonymes numérotés : la bibliothèque n'associe les paramètres que par nom.
            var numbered = new StringBuilder();
            var count = 0;
            foreach (var character in sql)
            {
                numbered.Append(character);
                if (character == '?') numbered.Append(++count);
            }
            command.CommandText = numbered.ToString();
            for (var i = 0; i < values.Length; i++)
                command.Parameters.AddWithValue($"?{i + 1}", values[i] ?? DBNull.Value);
            var rows = new List<T>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) rows.Add(map(reader));
            return rows;
        }
        catch (SqliteException error)
        {
            throw new DiskException(Tr("Base de données : %@", error.Message));
        }
    }

    public void Transaction(Action body)
    {
        Execute("BEGIN IMMEDIATE");
        try
        {
            body();
            Execute("COMMIT");
        }
        catch
        {
            try { Execute("ROLLBACK"); } catch (DiskException) { }
            throw;
        }
    }

    public static double Now => DateTime.UtcNow.Subtract(DateTime.UnixEpoch).TotalSeconds;
}

internal static class ReaderExtensions
{
    public static long Long(this SqliteDataReader reader, int i) =>
        reader.IsDBNull(i) ? 0 : reader.GetValue(i) is long exact ? exact : (long)reader.GetDouble(i);

    public static double? Real(this SqliteDataReader reader, int i) =>
        reader.IsDBNull(i) ? null : reader.GetDouble(i);

    public static string? Text(this SqliteDataReader reader, int i) =>
        reader.IsDBNull(i) ? null : reader.GetString(i);
}
