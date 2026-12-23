import CryptoKit
import Darwin
import Foundation

public struct CopyJob: Identifiable, Hashable, Sendable {
    public enum Status: String, Sendable {
        case waiting = "en attente"
        case paused = "en pause"
        case disconnected = "disque débranché"
        case done = "terminée"
    }

    public let id: Int64
    public let sourceUUID: String
    public let sourceName: String
    public let destinationUUID: String
    public let destinationName: String
    /// Dossier créé à la racine de la destination (vide : la racine).
    public let folder: String
    public let skipExisting: Bool
    public let status: Status
    public let total: Int
    public let totalBytes: Int64
    public let copied: Int
    public let skipped: Int
    public let failed: Int
    public let doneBytes: Int64

    public var pending: Int { total - copied - skipped - failed }
}

public struct CopyFailure: Identifiable, Hashable, Sendable {
    public let id: Int64
    public let jobID: Int64
    public let source: String
    public let destination: String
    public let path: String
    public let message: String
}

public struct CopyProgress: Sendable {
    public var doneFiles = 0
    public var totalFiles = 0
    public var doneBytes: Int64 = 0
    public var totalBytes: Int64 = 0
    /// Octets écrits depuis le lancement, pour estimer le débit.
    public var writtenBytes: Int64 = 0
    public var currentPath = ""
    public var verifying = false
}

public struct CopyDisconnected: LocalizedError {
    public let disk: String
    public var errorDescription: String? { tr("%@ a été débranché pendant la copie.", disk) }
}

private struct CopyError: LocalizedError {
    let errorDescription: String?
    init(_ message: String) { errorDescription = message }
}

private struct Item {
    let id: Int64
    let path: String
    let size: Int64
    let hash: String?
}

private enum Outcome {
    case copied
    case skipped(String)
}

extension Database {
    /// Crée une copie à partir de fichiers d'un même disque source.
    @discardableResult
    public func createCopy(
        _ rows: [FileRow], to destination: Volume, folder: String, skipExisting: Bool
    ) throws -> Int64 {
        guard let source = rows.first, rows.allSatisfy({ $0.diskUUID == source.diskUUID }),
              source.diskUUID != destination.uuid else {
            throw CopyError(tr("La copie doit aller d'un disque vers un autre."))
        }
        var id: Int64 = 0
        try transaction {
            try execute("""
                INSERT INTO copy_jobs(source_uuid, source_name, dest_uuid, dest_name, folder,
                  skip_existing, status, created_at) VALUES(?,?,?,?,?,?,?,?)
                """, [source.diskUUID, source.diskName, destination.uuid, destination.name,
                      folder.trimmingCharacters(in: CharacterSet(charactersIn: "/ ")),
                      skipExisting ? 1 : 0, CopyJob.Status.waiting.rawValue,
                      Date().timeIntervalSince1970])
            id = try query("SELECT last_insert_rowid()") { $0.int(0) }[0]
            for row in rows {
                try execute(
                    "INSERT OR IGNORE INTO copy_items(job_id, path, size, hash) VALUES(?,?,?,?)",
                    [id, row.path, row.size, row.hash.isEmpty ? nil : row.hash])
            }
        }
        return id
    }

    public func copyJobs() throws -> [CopyJob] {
        try query("""
            SELECT j.id, j.source_uuid, j.source_name, j.dest_uuid, j.dest_name, j.folder,
              j.skip_existing, j.status, COUNT(i.id), TOTAL(i.size),
              TOTAL(i.status='copié'), TOTAL(i.status='ignoré'), TOTAL(i.status='échec'),
              TOTAL(CASE WHEN i.status<>'attente' THEN i.size END)
            FROM copy_jobs j LEFT JOIN copy_items i ON i.job_id=j.id
            GROUP BY j.id ORDER BY j.created_at DESC
            """) { row in
            CopyJob(
                id: row.int(0), sourceUUID: row.string(1)!, sourceName: row.string(2)!,
                destinationUUID: row.string(3)!, destinationName: row.string(4)!,
                folder: row.string(5) ?? "", skipExisting: row.int(6) == 1,
                status: CopyJob.Status(rawValue: row.string(7) ?? "") ?? .paused,
                total: Int(row.int(8)), totalBytes: row.int(9), copied: Int(row.int(10)),
                skipped: Int(row.int(11)), failed: Int(row.int(12)), doneBytes: row.int(13))
        }
    }

    public func copyFailures(job: Int64? = nil) throws -> [CopyFailure] {
        try query("""
            SELECT i.id, j.id, j.source_name, j.dest_name, i.path, i.message
            FROM copy_items i JOIN copy_jobs j ON j.id=i.job_id
            WHERE i.status='échec' AND (? IS NULL OR j.id=?) ORDER BY j.created_at DESC, i.path
            """, [job, job]) { row in
            CopyFailure(
                id: row.int(0), jobID: row.int(1), source: row.string(2)!,
                destination: row.string(3)!, path: row.string(4)!, message: row.string(5) ?? "")
        }
    }

    public func setCopyStatus(_ job: Int64, _ status: CopyJob.Status) throws {
        try execute("UPDATE copy_jobs SET status=? WHERE id=?", [status.rawValue, job])
    }

    public func retryCopy(_ job: Int64) throws {
        try execute(
            "UPDATE copy_items SET status='attente', message=NULL WHERE job_id=? AND status='échec'",
            [job])
        try setCopyStatus(job, .waiting)
    }

    public func deleteCopy(_ job: Int64) throws {
        try execute("DELETE FROM copy_jobs WHERE id=?", [job])
    }
}

/// Copie fichier par fichier, reprenable à l'octet près. Ne modifie jamais la source et
/// n'écrase aucun fichier de la destination.
public struct Copier {
    private let database: Database

    public init(database: Database) { self.database = database }

    static func partialName(for path: String) -> String {
        let digest = SHA256.hash(data: Data(path.utf8)).prefix(8)
        return Exclusions.partialPrefix + digest.map { String(format: "%02x", $0) }.joined()
    }

    public func run(
        _ job: CopyJob, source: Volume, destination: Volume,
        currentUUID: @Sendable (URL) -> String? = { Volume.read(at: $0)?.uuid },
        progress: @Sendable (CopyProgress) -> Void = { _ in }
    ) async throws {
        func checkDisks() throws {
            if currentUUID(source.root) != job.sourceUUID {
                throw CopyDisconnected(disk: job.sourceName)
            }
            if currentUUID(destination.root) != job.destinationUUID {
                throw CopyDisconnected(disk: job.destinationName)
            }
        }
        let items = try database.query(
            "SELECT id, path, size, hash FROM copy_items WHERE job_id=? AND status='attente' "
                + "ORDER BY path", [job.id]
        ) { Item(id: $0.int(0), path: $0.string(1)!, size: $0.int(2), hash: $0.string(3)) }
        var state = CopyProgress()
        state.totalFiles = job.total
        state.totalBytes = job.totalBytes
        state.doneFiles = job.total - items.count
        state.doneBytes = job.doneBytes

        for item in items {
            try Task.checkCancellation()
            try checkDisks()
            state.currentPath = item.path
            state.verifying = false
            progress(state)
            let before = state.doneBytes
            var status = "copié"
            var message: String?
            do {
                let outcome = try copy(
                    item, job: job, source: source, destination: destination,
                    state: &state, progress: progress)
                if case .skipped(let reason) = outcome {
                    status = "ignoré"
                    message = reason
                }
            } catch let error as CancellationError {
                throw error
            } catch {
                // Une erreur due à un débranchement ne condamne pas le fichier.
                try checkDisks()
                status = "échec"
                message = error.localizedDescription
            }
            try database.execute(
                "UPDATE copy_items SET status=?, message=? WHERE id=?", [status, message, item.id])
            state.doneBytes = before + item.size
            state.doneFiles += 1
            progress(state)
        }
        try database.setCopyStatus(job.id, .done)
    }

    private func copy(
        _ item: Item, job: CopyJob, source: Volume, destination: Volume,
        state: inout CopyProgress, progress: @Sendable (CopyProgress) -> Void
    ) throws -> Outcome {
        let files = FileManager.default
        let origin = source.root.appendingPathComponent(item.path)
        let relative = job.folder.isEmpty ? item.path : "\(job.folder)/\(item.path)"
        let target = destination.root.appendingPathComponent(relative)
        let size = try (files.attributesOfItem(atPath: origin.path)[.size] as? Int64) ?? -1
        if size != item.size { throw CopyError(tr("Fichier modifié depuis le scan : rescanner.")) }

        if job.skipExisting, let hash = item.hash, item.size > 0,
           let other = try existing(hash, on: destination) {
            return .skipped(tr("Déjà présent : %@", other))
        }
        if files.fileExists(atPath: target.path) {
            let expected = try item.hash ?? FileHasher.sha256(of: origin)
            if try FileHasher.sha256(of: target) != expected {
                throw CopyError(tr("Un fichier différent porte déjà ce nom sur la destination."))
            }
            try record(item, at: relative, hash: expected, job: job, destination: destination)
            return .skipped(tr("Déjà présent au même emplacement"))
        }

        let directory = target.deletingLastPathComponent()
        try files.createDirectory(at: directory, withIntermediateDirectories: true)
        let partial = directory.appendingPathComponent(Self.partialName(for: item.path))
        var offset = (try? files.attributesOfItem(atPath: partial.path)[.size] as? Int64) ?? 0
        if offset > item.size { offset = 0 }
        let free = try files.attributesOfFileSystem(forPath: directory.path)[.systemFreeSize]
        if let free = free as? Int64, free < item.size - offset {
            throw CopyError(tr("Espace insuffisant sur la destination."))
        }

        let expected = try item.hash ?? FileHasher.sha256(of: origin)
        let before = state.doneBytes
        while true {
            state.doneBytes = before + offset
            try transfer(origin, to: partial, from: offset, state: &state, progress: progress)
            state.verifying = true
            progress(state)
            if try FileHasher.sha256(of: partial) == expected { break }
            try files.removeItem(at: partial)
            // Un morceau repris peut être abîmé : on recommence une fois depuis le début.
            if offset == 0 {
                throw CopyError(tr("La copie relue diffère de l'original (modifié ou mal lu)."))
            }
            offset = 0
            state.verifying = false
        }
        // Dates, droits, tags Finder et attributs étendus ; sans effet bloquant.
        _ = copyfile(origin.path, partial.path, nil, copyfile_flags_t(COPYFILE_METADATA))
        try files.moveItem(at: partial, to: target)
        try record(item, at: relative, hash: expected, job: job, destination: destination)
        return .copied
    }

    private func transfer(
        _ origin: URL, to partial: URL, from offset: Int64,
        state: inout CopyProgress, progress: @Sendable (CopyProgress) -> Void
    ) throws {
        func failure() -> Error { NSError(domain: NSPOSIXErrorDomain, code: Int(errno)) }
        let input = open(origin.path, O_RDONLY)
        guard input >= 0 else { throw failure() }
        defer { close(input) }
        let output = open(partial.path, O_WRONLY | O_CREAT, 0o644)
        guard output >= 0 else { throw failure() }
        defer { close(output) }
        _ = fcntl(input, F_NOCACHE, 1)
        _ = fcntl(output, F_NOCACHE, 1)
        guard ftruncate(output, offset) == 0, lseek(output, offset, SEEK_SET) == offset,
              lseek(input, offset, SEEK_SET) == offset else { throw failure() }

        let size = FileHasher.chunkSize
        let buffer = UnsafeMutableRawBufferPointer.allocate(byteCount: size, alignment: 16384)
        defer { buffer.deallocate() }
        var lastReport = Date()
        while true {
            try Task.checkCancellation()
            let count = read(input, buffer.baseAddress, size)
            if count < 0 { throw failure() }
            if count == 0 { break }
            var written = 0
            while written < count {
                let result = write(output, buffer.baseAddress! + written, count - written)
                if result <= 0 { throw failure() }
                written += result
            }
            state.doneBytes += Int64(count)
            state.writtenBytes += Int64(count)
            if Date().timeIntervalSince(lastReport) > 0.3 {
                lastReport = Date()
                progress(state)
            }
        }
        if fsync(output) != 0 { throw failure() }
    }

    /// Chemin d'un fichier de même contenu déjà sur la destination, s'il y est toujours.
    private func existing(_ hash: String, on destination: Volume) throws -> String? {
        try database.query("""
            SELECT f.path FROM files f JOIN disks d ON d.id=f.disk_id
            WHERE d.uuid=? AND f.hash=?
            """, [destination.uuid, hash]) { $0.string(0)! }
            .first {
                FileManager.default.fileExists(
                    atPath: destination.root.appendingPathComponent($0).path)
            }
    }

    /// Ajoute la copie à l'inventaire : la redondance est à jour sans rescanner.
    private func record(
        _ item: Item, at path: String, hash: String, job: CopyJob, destination: Volume
    ) throws {
        try database.execute("""
            INSERT INTO disks(uuid, name, filesystem, capacity, free, status)
            VALUES(?, ?, ?, ?, ?, 'partiel') ON CONFLICT(uuid) DO NOTHING
            """, [destination.uuid, destination.name, destination.filesystem,
                  destination.capacity, destination.free])
        let name = (path as NSString).lastPathComponent
        try database.execute("""
            INSERT OR REPLACE INTO files(disk_id, path, name, ext, size, mtime, ctime, hash,
              hashed_at, taken_at, camera, width, height, latitude, longitude, duration, codec,
              scan_seq)
            SELECT d.id, ?, ?, ?, f.size, f.mtime, f.ctime, ?, ?, f.taken_at, f.camera, f.width,
              f.height, f.latitude, f.longitude, f.duration, f.codec, d.scan_seq
            FROM files f JOIN disks s ON s.id=f.disk_id JOIN disks d ON d.uuid=?
            WHERE s.uuid=? AND f.path=?
            """, [path, name, (name as NSString).pathExtension.lowercased(), hash,
                  Date().timeIntervalSince1970, destination.uuid, job.sourceUUID, item.path])
    }
}
