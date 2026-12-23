import Foundation

struct Entry {
    let path: String  // relatif à la racine, en NFC (HFS+ renvoie du NFD)
    let url: URL
    let size: Int64
    let mtime: Double
    let ctime: Double?
}

public enum Exclusions {
    static let names: Set<String> = [
        ".DS_Store", ".Spotlight-V100", ".Trashes", ".Trash", ".fseventsd", ".TemporaryItems",
        ".DocumentRevisions-V100", ".MobileBackups", ".apdisk", ".VolumeIcon.icns",
        "Backups.backupdb", "$RECYCLE.BIN", "System Volume Information", "Thumbs.db",
        ".HFS+ Private Directory Data\r", ".journal", ".journal_info_block",
    ]

    /// Fichiers temporaires d'une copie en cours.
    static let partialPrefix = ".inventaire-partiel-"

    public static func isExcluded(name: String, path: String) -> Bool {
        if names.contains(name) || name.hasPrefix("._") || name.hasPrefix(partialPrefix) {
            return true
        }
        if name.hasSuffix(".backupbundle") { return true }
        // Vignettes générées par Photos.
        return path.contains(".photoslibrary/resources/derivatives")
    }
}

enum Walker {
    static let keys: [URLResourceKey] = [
        .isDirectoryKey, .isRegularFileKey, .isSymbolicLinkKey, .fileSizeKey,
        .contentModificationDateKey, .creationDateKey,
    ]

    private static func isDataless(_ url: URL) -> Bool {
        var info = stat()
        return lstat(url.path, &info) == 0 && info.st_flags & UInt32(SF_DATALESS) != 0
    }

    /// Lève une erreur si la racine est illisible ; les sous-dossiers illisibles sont listés.
    /// - Parameter skipping: chemins relatifs à ne pas parcourir.
    static func walk(_ root: URL, skipping: Set<String> = []) throws -> (entries: [Entry], unreadable: [String]) {
        var entries: [Entry] = []
        var unreadable: [String] = []
        var stack: [(URL, String)] = [(root, "")]
        while let (directory, prefix) = stack.popLast() {
            try Task.checkCancellation()
            let children: [URL]
            do {
                children = try FileManager.default.contentsOfDirectory(
                    at: directory, includingPropertiesForKeys: keys)
            } catch {
                if prefix.isEmpty { throw error }
                unreadable.append(prefix)
                continue
            }
            for url in children {
                let name = url.lastPathComponent.precomposedStringWithCanonicalMapping
                let path = prefix.isEmpty ? name : "\(prefix)/\(name)"
                if Exclusions.isExcluded(name: name, path: path) || skipping.contains(path) { continue }
                // Fichiers restés dans iCloud : les lire les téléchargerait.
                if isDataless(url) { continue }
                guard let values = try? url.resourceValues(forKeys: Set(keys)) else {
                    unreadable.append(path)
                    continue
                }
                if values.isSymbolicLink == true { continue }
                if values.isDirectory == true {
                    stack.append((url, path))
                } else if values.isRegularFile == true {
                    entries.append(Entry(
                        path: path, url: url, size: Int64(values.fileSize ?? 0),
                        mtime: values.contentModificationDate?.timeIntervalSince1970 ?? 0,
                        ctime: values.creationDate?.timeIntervalSince1970))
                }
            }
        }
        // Ordre par chemin : limite les déplacements de tête sur un disque mécanique.
        return (entries.sorted { $0.path < $1.path }, unreadable)
    }
}
