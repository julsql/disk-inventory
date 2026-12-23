import Foundation

public struct Disk: Identifiable, Hashable, Sendable {
    public let id: Int64
    public let uuid: String
    public let name: String
    public let filesystem: String
    public let capacity: Int64
    public let free: Int64
    public let lastScan: Date?
    public let status: String
    public let unreadableFolders: Int
    public let files: Int
    public let size: Int64
    public let errors: Int
    public let corrupted: Int
}

public struct FileRow: Identifiable, Hashable, Sendable {
    public let id: Int64
    public let diskUUID: String
    public let diskName: String
    public let path: String
    /// Chemin absolu quand le disque est monté sous son nom.
    public var fullPath: String {
        "\(LocalSource.path(of: diskUUID) ?? "/Volumes/\(diskName)")/\(path)"
    }
    public let name: String
    public let size: Int64
    public let hash: String
    public let modified: Date
    /// Dépend du rapport : chemin sur l'autre disque, liste des disques, erreur…
    public let note: String
    public let media: String
    /// Nombre d'exemplaires de ce contenu, tous disques confondus (0 : vide ou illisible).
    public let copies: Int
    /// Nombre de disques différents qui ont ce contenu.
    public let diskCount: Int
}

public enum Comparison: String, CaseIterable, Sendable {
    case onlyFirst, onlySecond, common, conflicts
}

extension Database {
    public func disks() throws -> [Disk] {
        try query("""
            SELECT d.id, d.uuid, d.name, d.filesystem, d.capacity, d.free, d.last_scan_at,
              d.status, d.unreadable_folders, COUNT(f.id), TOTAL(f.size), COUNT(f.error),
              TOTAL(f.corrupted)
            FROM disks d LEFT JOIN files f ON f.disk_id=d.id
            GROUP BY d.id ORDER BY d.name
            """) { row in
            Disk(
                id: row.int(0), uuid: row.string(1)!, name: row.string(2)!,
                filesystem: row.string(3) ?? "", capacity: row.int(4), free: row.int(5),
                lastScan: row.double(6).map(Date.init(timeIntervalSince1970:)),
                status: row.string(7) ?? "", unreadableFolders: Int(row.int(8)),
                files: Int(row.int(9)), size: row.int(10), errors: Int(row.int(11)),
                corrupted: Int(row.int(12)))
        }
    }

    public func forget(disk: Int64) throws {
        try execute("DELETE FROM disks WHERE id=?", [disk])
    }

    private func files(
        note: String, where condition: String, order: String = "d.name, f.path",
        _ values: [Any?]
    ) throws -> [FileRow] {
        try query("""
            SELECT f.id, d.uuid, d.name, f.path, f.name, f.size, f.hash, f.mtime, \(note),
              f.taken_at, f.camera, f.width, f.height, f.duration, f.codec, c.copies, c.disks
            FROM files f JOIN disks d ON d.id=f.disk_id
            LEFT JOIN (
              SELECT y.hash, COUNT(*) AS copies,
                COUNT(DISTINCT COALESCE(x.device, x.uuid)) AS disks
              FROM files y JOIN disks x ON x.id=y.disk_id
              WHERE y.hash IS NOT NULL AND y.size>0 GROUP BY y.hash) c ON c.hash=f.hash
            WHERE \(condition) ORDER BY \(order)
            """, values) { row in
            var media: [String] = []
            if let taken = row.string(9) { media.append(taken) }
            if let camera = row.string(10) { media.append(camera) }
            if row.int(11) > 0 { media.append("\(row.int(11))×\(row.int(12))") }
            if let duration = row.double(13) {
                media.append(String(format: "%d:%02d", Int(duration) / 60, Int(duration) % 60))
            }
            if let codec = row.string(14) { media.append(codec) }
            return FileRow(
                id: row.int(0), diskUUID: row.string(1)!, diskName: row.string(2)!,
                path: row.string(3)!, name: row.string(4)!, size: row.int(5),
                hash: row.string(6) ?? "", modified: Date(timeIntervalSince1970: row.double(7)!),
                note: row.string(8) ?? "", media: media.joined(separator: " · "),
                copies: Int(row.int(15)), diskCount: Int(row.int(16)))
        }
    }

    public func allFiles() throws -> [FileRow] {
        try files(note: "COALESCE(f.error, '')", where: "1", [])
    }

    /// Les fichiers vides sont ignorés : ils ont tous le même hash.
    public func compare(_ first: Int64, _ second: Int64, _ kind: Comparison) throws -> [FileRow] {
        let other = kind == .onlySecond ? first : second
        let own = kind == .onlySecond ? second : first
        let onOther = "SELECT 1 FROM files o WHERE o.disk_id=? AND o.hash=f.hash"
        let base = "f.disk_id=? AND f.hash IS NOT NULL AND f.size>0"
        switch kind {
        case .onlyFirst, .onlySecond:
            return try files(
                note: "''", where: "\(base) AND NOT EXISTS(\(onOther))", [own, other])
        case .common:
            return try files(
                note: "(SELECT MIN(o.path) FROM files o WHERE o.disk_id=? AND o.hash=f.hash)",
                where: "\(base) AND EXISTS(\(onOther))", [other, own, other])
        case .conflicts:
            return try files(
                note: "?",
                where: """
                    \(base) AND EXISTS(SELECT 1 FROM files o
                      WHERE o.disk_id=? AND o.path=f.path AND o.hash<>f.hash)
                    """,
                [tr("contenu différent sur l'autre disque"), own, other])
        }
    }

    /// Fichiers dont le contenu est présent sur moins de `minimumDisks` disques.
    public func underReplicated(disk: Int64?, minimumDisks: Int) throws -> [FileRow] {
        let count = """
            (SELECT COUNT(DISTINCT COALESCE(x.device, x.uuid))
             FROM files o JOIN disks x ON x.id=o.disk_id WHERE o.hash=f.hash)
            """
        return try files(
            note: """
                (SELECT group_concat(DISTINCT x.name) FROM files o JOIN disks x ON x.id=o.disk_id
                 WHERE o.hash=f.hash)
                """,
            where: """
                f.hash IS NOT NULL AND f.size>0 AND (? IS NULL OR f.disk_id=?) AND \(count) < ?
                """,
            [disk, disk, minimumDisks])
    }

    /// Fichiers présents plusieurs fois sur un même disque, les plus gros d'abord.
    public func duplicates(disk: Int64?) throws -> [FileRow] {
        let count = "(SELECT COUNT(*) FROM files o WHERE o.hash=f.hash AND o.disk_id=f.disk_id)"
        return try files(
            note: "\(count) || ' ' || ?",
            where: "f.hash IS NOT NULL AND f.size>0 AND (? IS NULL OR f.disk_id=?) AND \(count)>1",
            order: "f.size DESC, f.hash, d.name, f.path",
            [tr("exemplaires"), disk, disk])
    }

    public func search(_ text: String) throws -> [FileRow] {
        let escaped = text.precomposedStringWithCanonicalMapping
            .replacingOccurrences(of: "\\", with: "\\\\")
            .replacingOccurrences(of: "%", with: "\\%")
            .replacingOccurrences(of: "_", with: "\\_")
        return try files(
            note: "''", where: "f.path LIKE ? ESCAPE '\\' OR f.hash=?",
            ["%\(escaped)%", text.lowercased()])
    }

    /// Fichiers illisibles ou dont le contenu a changé sans modification.
    public func problems() throws -> [FileRow] {
        try files(
            note: "CASE WHEN f.corrupted=1 THEN ? ELSE f.error END",
            where: "f.corrupted=1 OR f.error IS NOT NULL", [tr("CORROMPU")])
    }
}

public enum Summary {
    public static func csv(_ rows: [FileRow]) -> String {
        func quote(_ value: String) -> String {
            "\"\(value.replacingOccurrences(of: "\"", with: "\"\""))\""
        }
        let header = tr("disque;chemin;taille;copies;disques;sha256;modifié;info;média")
        let lines = rows.map { row in
            [row.diskName, row.path, String(row.size), String(row.copies),
             String(row.diskCount), row.hash,
             row.modified.ISO8601Format(), row.note, row.media]
                .map(quote).joined(separator: ";")
        }
        return ([header] + lines).joined(separator: "\n") + "\n"
    }
}
