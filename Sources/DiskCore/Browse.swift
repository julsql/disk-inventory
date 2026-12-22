import Foundation

public enum Category: String, CaseIterable, Sendable {
    case all = "Tous les types"
    case photos = "Photos"
    case videos = "Vidéos"
    case audio = "Audio"
    case documents = "Documents"
    case other = "Autres"

    private static let videoExtensions: Set<String> = [
        "mov", "mp4", "m4v", "avi", "mkv", "3gp", "mts", "m2ts", "wmv", "mpg", "mpeg",
    ]
    private static let audioExtensions: Set<String> = [
        "mp3", "m4a", "wav", "aac", "aiff", "flac", "ogg", "wma",
    ]
    private static let documentExtensions: Set<String> = [
        "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "rtf", "odt", "ods", "pages",
        "numbers", "key", "csv", "md",
    ]

    public static func of(_ name: String) -> Category {
        let ext = (name as NSString).pathExtension.lowercased()
        if MediaMetadata.images.contains(ext) { return .photos }
        if videoExtensions.contains(ext) { return .videos }
        if audioExtensions.contains(ext) { return .audio }
        if documentExtensions.contains(ext) { return .documents }
        return .other
    }
}

public enum CopyFilter: String, CaseIterable, Sendable {
    case all = "Toutes les copies"
    case none = "Aucune copie"
    case singleDisk = "Sur un seul disque"
    case two = "2 exemplaires"
    case many = "3 exemplaires ou plus"

    func matches(_ row: FileRow) -> Bool {
        switch self {
        case .all: true
        case .none: row.copies == 1
        case .singleDisk: row.diskCount == 1
        case .two: row.copies == 2
        case .many: row.copies >= 3
        }
    }
}

public struct FileFilter: Hashable, Sendable {
    public var text = ""
    public var diskUUID: String?
    public var category = Category.all
    public var copies = CopyFilter.all

    public init() {}

    public func apply(_ rows: [FileRow]) -> [FileRow] {
        let needle = text.precomposedStringWithCanonicalMapping
        return rows.filter { row in
            (diskUUID == nil || row.diskUUID == diskUUID)
                && copies.matches(row)
                && (category == .all || Category.of(row.name) == category)
                && (needle.isEmpty || row.path.localizedStandardContains(needle))
        }
    }
}

/// Nœud de l'arborescence disque > dossiers > fichiers, avec les totaux du sous-arbre.
public struct Node: Identifiable, Sendable {
    public let id: String
    public let name: String
    public var files = 0
    public var size: Int64 = 0
    /// Fichiers sans aucune copie.
    public var alone = 0
    public var minCopies = Int.max
    public var maxCopies = 0
    public var fileID: FileRow.ID?
    public var children: [Node]?

    public var status: String {
        if fileID != nil {
            return maxCopies == 0 ? "—" : maxCopies == 1 ? "Aucune copie" : "×\(maxCopies)"
        }
        if maxCopies == 0 { return "—" }
        if alone == 0 { return "Tout est copié (×\(minCopies) à ×\(maxCopies))" }
        if alone == files { return "Aucune copie" }
        return "\(alone) sur \(files) sans copie"
    }
}

public enum Tree {
    private final class Builder {
        var folders: [String: Builder] = [:]
        var rows: [FileRow] = []

        func node(id: String, name: String) -> Node {
            var children = folders.map { $1.node(id: "\(id)/\($0)", name: $0) }
            children += rows.map { row in
                Node(
                    id: "\(id)#\(row.id)", name: row.name, files: 1, size: row.size,
                    alone: row.copies == 1 ? 1 : 0,
                    minCopies: row.copies == 0 ? .max : row.copies, maxCopies: row.copies,
                    fileID: row.id)
            }
            var node = Node(id: id, name: name)
            for child in children {
                node.files += child.files
                node.size += child.size
                node.alone += child.alone
                node.minCopies = min(node.minCopies, child.minCopies)
                node.maxCopies = max(node.maxCopies, child.maxCopies)
            }
            node.children = children.sorted { ($0.size, $1.name) > ($1.size, $0.name) }
            return node
        }
    }

    public static func build(_ rows: [FileRow]) -> [Node] {
        var disks: [String: (name: String, root: Builder)] = [:]
        for row in rows {
            let disk = disks[row.diskUUID] ?? (row.diskName, Builder())
            disks[row.diskUUID] = disk
            var folder = disk.root
            for part in row.path.split(separator: "/").dropLast().map(String.init) {
                let next = folder.folders[part] ?? Builder()
                folder.folders[part] = next
                folder = next
            }
            folder.rows.append(row)
        }
        return disks
            .map { $1.root.node(id: $0, name: $1.name) }
            .sorted { $0.name < $1.name }
    }
}
