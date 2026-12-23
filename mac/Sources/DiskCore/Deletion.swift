import Foundation

public struct DeletionError: LocalizedError {
    public let message: String
    public var errorDescription: String? { message }
}

extension Database {
    /// Met un dossier ou un fichier à la corbeille et le retire de l'inventaire, à condition que
    /// chacun de ses contenus ait un autre exemplaire vérifié sur un disque branché.
    /// - Parameter roots: racine de chaque disque branché, par UUID.
    public func delete(
        disk uuid: String, path: String, roots: [String: URL], trash: (URL) throws -> Void
    ) throws {
        guard let root = roots[uuid] else { throw DeletionError(message: tr("Disque non branché")) }
        let target = root.appendingPathComponent(path)
        let under = "d.uuid=? AND (f.path=? OR substr(f.path, 1, length(?))=?)"
        let rows = try query(
            "SELECT f.path, f.size, f.mtime, f.hash FROM files f JOIN disks d ON d.id=f.disk_id "
                + "WHERE \(under)", [uuid, path, path + "/", path + "/"]
        ) { (path: $0.string(0)!, size: $0.int(1), mtime: $0.double(2)!, hash: $0.string(3)) }
        // La racine d'un disque ne se supprime jamais.
        guard !path.isEmpty, !rows.isEmpty else {
            throw DeletionError(message: tr("Rien à supprimer : relancez un scan du disque."))
        }
        let changed = DeletionError(message: tr(
            "%@ a changé depuis le scan : relancez un scan avant de supprimer.", target.path))

        // Tout ce qui est réellement là doit être inventorié, à l'identique.
        let known = Dictionary(rows.map { ($0.path, $0) }, uniquingKeysWith: { first, _ in first })
        var isFolder: ObjCBool = false
        guard FileManager.default.fileExists(atPath: target.path, isDirectory: &isFolder) else {
            throw changed
        }
        var found: [String] = []
        if isFolder.boolValue {
            let (entries, unreadable) = try Walker.walk(target)
            guard unreadable.isEmpty else { throw changed }
            for entry in entries {
                let inside = "\(path)/\(entry.path)"
                guard let row = known[inside], row.size == entry.size,
                      abs(row.mtime - entry.mtime) < 1 else { throw changed }
                found.append(inside)
            }
        } else {
            guard let row = known[path], Self.matches(target, row.size, row.mtime) else {
                throw changed
            }
            found = [path]
        }

        let removed = target.standardizedFileURL.path.lowercased()
        var verified = Set<String>()
        for row in found.compactMap({ known[$0] }) where row.size > 0 {
            guard let hash = row.hash else { throw changed }
            if verified.contains(hash) { continue }
            let others = try query(
                "SELECT d.uuid, f.path, f.size, f.mtime FROM files f JOIN disks d ON d.id=f.disk_id "
                    + "WHERE f.hash=? AND f.corrupted=0", [hash]
            ) { (uuid: $0.string(0)!, path: $0.string(1)!, size: $0.int(2), mtime: $0.double(3)!) }
            let kept = others.contains { other in
                guard let base = roots[other.uuid] else { return false }
                let url = base.appendingPathComponent(other.path)
                let kept = url.standardizedFileURL.path.lowercased()
                return kept != removed && !kept.hasPrefix(removed + "/")
                    && Self.matches(url, other.size, other.mtime)
            }
            guard kept else {
                throw DeletionError(message: tr(
                    "Aucun autre exemplaire vérifiable de « %@ ». Branchez le disque qui le contient ou relancez un scan.",
                    row.path))
            }
            verified.insert(hash)
        }

        try trash(target)
        try execute(
            "DELETE FROM files WHERE disk_id=(SELECT id FROM disks WHERE uuid=?) "
                + "AND (path=? OR substr(path, 1, length(?))=?)",
            [uuid, path, path + "/", path + "/"])
    }

    private static func matches(_ url: URL, _ size: Int64, _ mtime: Double) -> Bool {
        guard let values = try? url.resourceValues(
            forKeys: [.fileSizeKey, .contentModificationDateKey, .isRegularFileKey]),
            values.isRegularFile == true, let date = values.contentModificationDate
        else { return false }
        return Int64(values.fileSize ?? 0) == size && abs(date.timeIntervalSince1970 - mtime) < 1
    }
}
