import Foundation

public struct ImportReport: Sendable {
    public var added: [String] = []
    public var updated: [String] = []
    public var skipped: [String] = []
}

extension Database {
    public static let exportExtension = "inventaire"

    /// Copie cohérente de la base en un seul fichier, même pendant un scan.
    public func export(to url: URL) throws {
        if FileManager.default.fileExists(atPath: url.path) {
            try FileManager.default.removeItem(at: url)
        }
        try execute("VACUUM INTO ?", [url.path])
    }

    /// Fusionne un inventaire exporté. Un disque déjà connu n'est remplacé que par un scan plus
    /// récent, et un scan complet n'est jamais écrasé par un scan partiel.
    /// - Parameter busy: UUID des disques en cours de scan, à ne pas toucher.
    public func importInventory(from url: URL, busy: Set<String> = []) throws -> ImportReport {
        // ATTACH créerait un fichier vide si la source n'existait pas.
        guard FileManager.default.fileExists(atPath: url.path) else {
            throw DatabaseError(message: tr("fichier introuvable"))
        }
        try execute("ATTACH DATABASE ? AS source", [url.path])
        defer { try? execute("DETACH DATABASE source") }

        var report = ImportReport()
        // Un export d'une ancienne version n'a pas la colonne `device`.
        let device = try query("PRAGMA source.table_info(disks)") { $0.string(1) ?? "" }
            .contains("device") ? "device" : "NULL"
        try transaction {
            let disks = try query(
                "SELECT id, uuid, name, last_scan_at, status FROM source.disks ORDER BY name"
            ) { (id: $0.int(0), uuid: $0.string(1) ?? "", name: $0.string(2) ?? "",
                 date: $0.double(3) ?? 0, complete: $0.string(4) == "complet") }

            for disk in disks {
                let local = try query(
                    "SELECT last_scan_at, status FROM main.disks WHERE uuid=?", [disk.uuid]
                ) { (date: $0.double(0) ?? 0, complete: $0.string(1) == "complet") }.first
                if let local {
                    let newer = disk.date > local.date && (disk.complete || !local.complete)
                    guard newer, !busy.contains(disk.uuid) else {
                        report.skipped.append(disk.name)
                        continue
                    }
                    try execute("DELETE FROM main.disks WHERE uuid=?", [disk.uuid])
                    report.updated.append(disk.name)
                } else {
                    report.added.append(disk.name)
                }
                let columns = """
                    uuid, name, filesystem, capacity, free, last_scan_at, status, scan_seq,
                    unreadable_folders
                    """
                try execute(
                    "INSERT INTO main.disks(\(columns), device) "
                        + "SELECT \(columns), \(device) FROM source.disks WHERE id=?", [disk.id])
                let fileColumns = """
                    path, name, ext, size, mtime, ctime, hash, hashed_at, error, corrupted,
                    taken_at, camera, width, height, latitude, longitude, duration, codec,
                    scan_seq
                    """
                try execute("""
                    INSERT INTO main.files(disk_id, \(fileColumns))
                    SELECT (SELECT id FROM main.disks WHERE uuid=?), \(fileColumns)
                    FROM source.files WHERE disk_id=?
                    """, [disk.uuid, disk.id])
            }
        }
        return report
    }
}
