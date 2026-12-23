import Foundation
import SQLite3

public struct DatabaseError: LocalizedError {
    public let message: String
    public var errorDescription: String? { tr("Base de données : %@", message) }
}

private let transient = unsafeBitCast(-1, to: sqlite3_destructor_type.self)

/// Une instance ne doit être utilisée que par une tâche à la fois.
public final class Database {
    private var handle: OpaquePointer?

    public static var defaultURL: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("DiskInventory/inventory.sqlite")
    }

    public init(url: URL = Database.defaultURL) throws {
        try FileManager.default.createDirectory(
            at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        guard sqlite3_open(url.path, &handle) == SQLITE_OK else { throw lastError() }
        sqlite3_busy_timeout(handle, 30_000)
        try execute("PRAGMA journal_mode=WAL")
        try execute("PRAGMA foreign_keys=ON")
        try migrate()
    }

    deinit { sqlite3_close(handle) }

    private func lastError() -> DatabaseError {
        DatabaseError(message: String(cString: sqlite3_errmsg(handle)))
    }

    private func migrate() throws {
        try execute("""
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
            """)
        try execute("""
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
            """)
        try execute("CREATE INDEX IF NOT EXISTS files_hash ON files(hash, disk_id)")
        // Support physique, quand plusieurs entrées le partagent (dossiers d'un même Mac).
        let columns = try query("PRAGMA table_info(disks)") { $0.string(1) ?? "" }
        if !columns.contains("device") { try execute("ALTER TABLE disks ADD COLUMN device TEXT") }
        try execute("""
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
            """)
        try execute("""
            CREATE TABLE IF NOT EXISTS copy_items(
              id INTEGER PRIMARY KEY,
              job_id INTEGER NOT NULL REFERENCES copy_jobs(id) ON DELETE CASCADE,
              path TEXT NOT NULL,
              size INTEGER NOT NULL,
              hash TEXT,
              status TEXT NOT NULL DEFAULT 'attente',
              message TEXT,
              UNIQUE(job_id, path))
            """)
    }

    public func execute(_ sql: String, _ values: [Any?] = []) throws {
        _ = try query(sql, values) { _ in () }
    }

    public func query<T>(_ sql: String, _ values: [Any?] = [], map: (Row) -> T) throws -> [T] {
        var statement: OpaquePointer?
        guard sqlite3_prepare_v2(handle, sql, -1, &statement, nil) == SQLITE_OK else {
            throw lastError()
        }
        defer { sqlite3_finalize(statement) }
        for (offset, value) in values.enumerated() {
            let index = Int32(offset + 1)
            switch value {
            case nil: sqlite3_bind_null(statement, index)
            case let v as Int: sqlite3_bind_int64(statement, index, Int64(v))
            case let v as Int64: sqlite3_bind_int64(statement, index, v)
            case let v as Double: sqlite3_bind_double(statement, index, v)
            case let v as String: sqlite3_bind_text(statement, index, v, -1, transient)
            default: throw DatabaseError(message: tr("type non géré : %@", String(describing: value)))
            }
        }
        var rows: [T] = []
        while true {
            switch sqlite3_step(statement) {
            case SQLITE_ROW: rows.append(map(Row(statement: statement!)))
            case SQLITE_DONE: return rows
            default: throw lastError()
            }
        }
    }

    public func transaction(_ body: () throws -> Void) throws {
        try execute("BEGIN IMMEDIATE")
        do {
            try body()
            try execute("COMMIT")
        } catch {
            try? execute("ROLLBACK")
            throw error
        }
    }
}

public struct Row {
    let statement: OpaquePointer

    private func isNull(_ i: Int32) -> Bool { sqlite3_column_type(statement, i) == SQLITE_NULL }
    public func int(_ i: Int32) -> Int64 { sqlite3_column_int64(statement, i) }
    public func double(_ i: Int32) -> Double? {
        isNull(i) ? nil : sqlite3_column_double(statement, i)
    }
    public func string(_ i: Int32) -> String? {
        sqlite3_column_text(statement, i).map { String(cString: $0) }
    }
}
