import Foundation

/// Dossier du Mac inventorié comme un disque. Tous les dossiers d'un même Mac sont sur le même
/// support : ils ne comptent pas comme des copies les uns des autres.
public enum LocalSource {
    public static let machineID: String = {
        var bytes = [UInt8](repeating: 0, count: 16)
        var wait = timespec(tv_sec: 5, tv_nsec: 0)
        _ = gethostuuid(&bytes, &wait)
        return bytes.map { String(format: "%02x", $0) }.joined()
    }()

    public static var device: String { "mac:\(machineID)" }

    public static func uuid(for folder: URL, machine: String = machineID) -> String {
        "local:\(machine):\(folder.standardizedFileURL.path)"
    }

    /// Chemin du dossier, nil si l'identifiant désigne un disque.
    public static func path(of uuid: String) -> String? {
        let parts = uuid.split(separator: ":", maxSplits: 2).map(String.init)
        return parts.count == 3 && parts[0] == "local" ? parts[2] : nil
    }

    public static func isOnThisMac(_ uuid: String) -> Bool {
        uuid.hasPrefix("local:\(machineID):")
    }

    public static func volume(for folder: URL, name: String) -> Volume {
        let disk = Volume.read(at: folder)
        return Volume(
            uuid: uuid(for: folder), name: name, filesystem: disk?.filesystem ?? "",
            capacity: disk?.capacity ?? 0, free: disk?.free ?? 0,
            root: folder.standardizedFileURL)
    }

    /// Identifiant présent à cette racine : celui du volume, ou du dossier s'il existe encore.
    public static func currentUUID(at root: URL, expecting uuid: String) -> String? {
        if path(of: uuid) == nil { return Volume.read(at: root)?.uuid }
        return FileManager.default.fileExists(atPath: root.path) ? uuid : nil
    }

    /// Refuse les dossiers qui feraient lire deux fois les mêmes fichiers, ou hors du Mac.
    public static func validate(_ folder: URL, existing: [String]) throws {
        let path = folder.standardizedFileURL.path
        if path == "/" || path == "/Volumes" || path.hasPrefix("/Volumes/") {
            throw ScanError(message: tr("Choisissez un dossier de ce Mac (pas « / » ni un disque)."))
        }
        for uuid in existing where isOnThisMac(uuid) && uuid != self.uuid(for: folder) {
            guard let other = self.path(of: uuid) else { continue }
            if path.hasPrefix(other + "/") || other.hasPrefix(path + "/") {
                throw ScanError(message: tr("Ce dossier recoupe « %@ », déjà inventorié.", other))
            }
        }
    }
}
