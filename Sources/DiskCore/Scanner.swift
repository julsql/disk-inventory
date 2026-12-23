import Foundation

public struct ScanProgress: Sendable {
    public var doneFiles = 0
    public var totalFiles = 0
    public var doneBytes: Int64 = 0
    public var totalBytes: Int64 = 0
    /// Octets réellement lus (hors fichiers inchangés), pour estimer le débit.
    public var readBytes: Int64 = 0
    public var currentPath = ""
    public var listing = true

    public init() {}
}

public struct ScanReport: Sendable {
    public var files = 0
    public var hashed = 0
    public var errors = 0
    public var corrupted = 0
    public var removed = 0
    public var unreadableFolders = 0
}

public struct ScanError: LocalizedError {
    public let message: String
    public var errorDescription: String? { message }
}

private struct Known {
    let size: Int64
    let mtime: Double
    let hash: String?
}

public struct Scanner {
    private let database: Database

    public init(database: Database) { self.database = database }

    /// - Parameter verify: relit aussi les fichiers inchangés pour détecter la corruption.
    /// - Parameter currentUUID: UUID du volume actuellement monté à la racine.
    public func scan(
        _ volume: Volume,
        verify: Bool = false,
        currentUUID: @Sendable (URL) -> String? = { Volume.read(at: $0)?.uuid },
        progress: @Sendable (ScanProgress) -> Void = { _ in }
    ) async throws -> ScanReport {
        let (diskID, sequence) = try register(volume)
        do {
            let report = try await run(
                volume, diskID: diskID, sequence: sequence, verify: verify,
                currentUUID: currentUUID, progress: progress)
            try setStatus(diskID, "complet")
            return report
        } catch {
            try? setStatus(diskID, "interrompu")
            throw error
        }
    }

    private func register(_ volume: Volume) throws -> (Int64, Int64) {
        try database.execute("""
            INSERT INTO disks(uuid, name, filesystem, capacity, free, device, status, scan_seq)
            VALUES(?, ?, ?, ?, ?, ?, 'en cours', 1)
            ON CONFLICT(uuid) DO UPDATE SET name=excluded.name, filesystem=excluded.filesystem,
              capacity=excluded.capacity, free=excluded.free, status='en cours',
              scan_seq=scan_seq+1
            """, [volume.uuid, volume.name, volume.filesystem, volume.capacity, volume.free,
                  LocalSource.path(of: volume.uuid) == nil ? nil : LocalSource.device])
        return try database.query(
            "SELECT id, scan_seq FROM disks WHERE uuid=?", [volume.uuid]
        ) { ($0.int(0), $0.int(1)) }[0]
    }

    private func setStatus(_ diskID: Int64, _ status: String) throws {
        try database.execute(
            "UPDATE disks SET status=?, last_scan_at=? WHERE id=?",
            [status, Date().timeIntervalSince1970, diskID])
    }

    private func run(
        _ volume: Volume, diskID: Int64, sequence: Int64, verify: Bool,
        currentUUID: @Sendable (URL) -> String?,
        progress: @Sendable (ScanProgress) -> Void
    ) async throws -> ScanReport {
        var state = ScanProgress()
        progress(state)
        // La bibliothèque du dossier personnel ne contient que des données d'applications.
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        let (entries, unreadable) = try Walker.walk(
            volume.root, skipping: volume.root.path == home ? ["Library"] : [])
        state.listing = false
        state.totalFiles = entries.count
        state.totalBytes = entries.reduce(0) { $0 + $1.size }

        var known: [String: Known] = [:]
        _ = try database.query(
            "SELECT path, size, mtime, hash FROM files WHERE disk_id=?", [diskID]
        ) { known[$0.string(0)!] = Known(size: $0.int(1), mtime: $0.double(2)!, hash: $0.string(3)) }

        var report = ScanReport(files: entries.count, unreadableFolders: unreadable.count)
        // Les écritures sont groupées : aucun verrou n'est tenu pendant la lecture des fichiers,
        // ce qui permet de scanner plusieurs disques en parallèle.
        var pending: [(String, [Any?])] = []
        var lastFlush = Date()
        var lastReport = Date.distantPast
        func flush() throws {
            try database.transaction {
                for (sql, values) in pending { try database.execute(sql, values) }
            }
            pending.removeAll()
            lastFlush = Date()
        }
        defer { try? flush() }

        for entry in entries {
            try Task.checkCancellation()
            state.currentPath = entry.path
            let before = state.doneBytes
            let previous = known[entry.path]
            let unchanged = previous.map {
                $0.size == entry.size && abs($0.mtime - entry.mtime) < 1
            } ?? false

            if unchanged, !verify, previous?.hash != nil {
                pending.append(("UPDATE files SET scan_seq=? WHERE disk_id=? AND path=?",
                                [sequence, diskID, entry.path]))
            } else {
                do {
                    let hash = try FileHasher.sha256(of: entry.url) { count in
                        state.doneBytes += Int64(count)
                        state.readBytes += Int64(count)
                        if Date().timeIntervalSince(lastReport) > 0.3 {
                            lastReport = Date()
                            progress(state)
                        }
                    }
                    report.hashed += 1
                    if unchanged, let old = previous?.hash, old != hash {
                        // Contenu différent sans changement de date : on garde le hash d'origine.
                        report.corrupted += 1
                        pending.append((
                            "UPDATE files SET corrupted=1, scan_seq=? WHERE disk_id=? AND path=?",
                            [sequence, diskID, entry.path]))
                    } else {
                        let meta = await MediaMetadata.read(entry.url)
                        pending.append(upsert(entry, diskID, sequence, hash, nil, meta))
                    }
                } catch let error as CancellationError {
                    throw error
                } catch {
                    if currentUUID(volume.root) != volume.uuid {
                        throw ScanError(message: tr("%@ a été débranché pendant le scan.", volume.name))
                    }
                    report.errors += 1
                    pending.append(upsert(
                        entry, diskID, sequence, nil, error.localizedDescription, MediaMetadata()))
                }
            }
            state.doneBytes = before + entry.size
            state.doneFiles += 1
            if pending.count >= 500 || Date().timeIntervalSince(lastFlush) > 5 { try flush() }
            if Date().timeIntervalSince(lastReport) > 0.3 {
                lastReport = Date()
                progress(state)
            }
        }
        try flush()
        progress(state)

        // Purge des fichiers disparus, seulement si le bon disque est toujours là.
        guard currentUUID(volume.root) == volume.uuid else {
            throw ScanError(message: tr("%@ a été débranché pendant le scan.", volume.name))
        }
        var condition = "disk_id=? AND scan_seq<?"
        var values: [Any?] = [diskID, sequence]
        for folder in unreadable {
            condition += " AND path<>? AND substr(path, 1, length(?))<>?"
            values += [folder, folder + "/", folder + "/"]
        }
        report.removed = Int(try database.query(
            "SELECT COUNT(*) FROM files WHERE \(condition)", values) { $0.int(0) }[0])
        try database.execute("DELETE FROM files WHERE \(condition)", values)
        try database.execute(
            "UPDATE disks SET unreadable_folders=? WHERE id=?", [unreadable.count, diskID])
        return report
    }

    private func upsert(
        _ entry: Entry, _ diskID: Int64, _ sequence: Int64, _ hash: String?, _ error: String?,
        _ meta: MediaMetadata
    ) -> (String, [Any?]) {
        let name = (entry.path as NSString).lastPathComponent
        let values: [Any?] = [
            diskID, entry.path, name, (name as NSString).pathExtension.lowercased(), entry.size,
            entry.mtime, entry.ctime, hash, hash == nil ? nil : Date().timeIntervalSince1970,
            error, meta.takenAt, meta.camera, meta.width, meta.height, meta.latitude,
            meta.longitude, meta.duration, meta.codec, sequence,
        ]
        return ("""
            INSERT OR REPLACE INTO files(disk_id, path, name, ext, size, mtime, ctime, hash,
              hashed_at, error, taken_at, camera, width, height, latitude, longitude, duration,
              codec, scan_seq)
            VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)
            """, values)
    }
}
