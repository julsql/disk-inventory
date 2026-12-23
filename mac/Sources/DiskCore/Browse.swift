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
    case two = "Sur 2 disques"
    case many = "Sur 3 disques ou plus"

    func matches(_ row: FileRow) -> Bool {
        switch self {
        case .all: true
        case .none: row.diskCount == 1
        case .two: row.diskCount == 2
        case .many: row.diskCount >= 3
        }
    }
}

public struct FileFilter: Hashable, Sendable {
    public var text = ""
    public var diskUUID: String?
    public var copies = CopyFilter.all

    public init() {}

    public func apply(_ rows: [FileRow]) -> [FileRow] {
        let needle = text.precomposedStringWithCanonicalMapping
        return rows.filter { row in
            (diskUUID == nil || row.diskUUID == diskUUID)
                && copies.matches(row)
                && (needle.isEmpty || row.path.localizedStandardContains(needle))
        }
    }
}

public struct TypeFilter: Hashable, Sendable {
    public var category = Category.all
    /// Extension en minuscules (`""` : sans extension), nil pour toutes.
    public var format: String?

    public init() {}

    public static func format(of name: String) -> String {
        (name as NSString).pathExtension.lowercased()
    }

    public func apply(_ rows: [FileRow]) -> [FileRow] {
        if category == .all, format == nil { return rows }
        return rows.filter { row in
            (category == .all || Category.of(row.name) == category)
                && (format == nil || Self.format(of: row.name) == format)
        }
    }

    /// Formats présents dans la catégorie choisie, les plus fréquents d'abord.
    public func formats(in rows: [FileRow]) -> [(name: String, count: Int)] {
        var counts: [String: Int] = [:]
        for row in rows where category == .all || Category.of(row.name) == category {
            counts[Self.format(of: row.name), default: 0] += 1
        }
        return counts.map { (name: $0.key, count: $0.value) }
            .sorted { ($1.count, $0.name) < ($0.count, $1.name) }
    }
}

/// Nœud de l'arborescence disque > dossiers > fichiers, avec les totaux du sous-arbre.
public struct Node: Identifiable, Sendable {
    public let id: String
    public let name: String
    public var path = ""
    public var diskUUID = ""
    /// Chemin depuis la racine du disque (vide pour la racine).
    public var relativePath = ""
    public var files = 0
    public var size: Int64 = 0
    /// Fichiers présents sur un seul disque : un doublon sur le même disque ne protège pas.
    public var alone = 0
    public var minDisks = Int.max
    public var maxDisks = 0
    public var fileID: FileRow.ID?
    public var children: [Node]?

    public var status: String {
        if maxDisks == 0 { return "—" }
        if alone == files { return tr("Aucune copie") }
        if alone > 0 { return tr("%@ sur %@ sans copie", alone, files) }
        if fileID != nil { return tr("Sur %@ disques", maxDisks) }
        let range = minDisks == maxDisks ? "\(maxDisks)" : tr("%@ à %@", minDisks, maxDisks)
        return tr("Tout est copié (%@ disques)", range)
    }
}

/// Ligne affichée de l'arborescence, avec sa profondeur.
public struct VisibleNode: Identifiable, Sendable {
    public let node: Node
    public let depth: Int
    public var id: Node.ID { node.id }
}

public enum Tree {
    /// Lignes à afficher : les racines, puis le contenu des dossiers dépliés, à toute profondeur.
    public static func visible(_ nodes: [Node], expanded: Set<Node.ID>, depth: Int = 0)
        -> [VisibleNode]
    {
        nodes.flatMap { node in
            [VisibleNode(node: node, depth: depth)]
                + (expanded.contains(node.id)
                    ? visible(node.children ?? [], expanded: expanded, depth: depth + 1) : [])
        }
    }

    private final class Builder {
        var folders: [String: Builder] = [:]
        var rows: [FileRow] = []

        func node(id: String, name: String, disk: (uuid: String, name: String), relative: String)
            -> Node
        {
            let root = LocalSource.path(of: disk.uuid) ?? "/Volumes/\(disk.name)"
            let path = root + (relative.isEmpty ? "" : "/\(relative)")
            var children = folders.map {
                $1.node(
                    id: "\(id)/\($0)", name: $0, disk: disk,
                    relative: relative.isEmpty ? $0 : "\(relative)/\($0)")
            }
            children += rows.map { row in
                Node(
                    id: "\(id)#\(row.id)", name: row.name, path: row.fullPath, diskUUID: disk.uuid,
                    relativePath: row.path, files: 1, size: row.size,
                    alone: row.diskCount == 1 ? 1 : 0,
                    minDisks: row.diskCount == 0 ? .max : row.diskCount, maxDisks: row.diskCount,
                    fileID: row.id)
            }
            var node = Node(
                id: id, name: name, path: path, diskUUID: disk.uuid, relativePath: relative)
            for child in children {
                node.files += child.files
                node.size += child.size
                node.alone += child.alone
                node.minDisks = min(node.minDisks, child.minDisks)
                node.maxDisks = max(node.maxDisks, child.maxDisks)
            }
            node.children = children.sorted { ($0.size, $1.name) > ($1.size, $0.name) }
            return node
        }
    }

    /// Nœuds sélectionnés, dans l'ordre de l'arborescence.
    public static func selected(_ ids: Set<Node.ID>, in nodes: [Node]) -> [Node] {
        if ids.isEmpty { return [] }
        return nodes.flatMap {
            (ids.contains($0.id) ? [$0] : []) + selected(ids, in: $0.children ?? [])
        }
    }

    /// Fichiers contenus dans les nœuds choisis (dossiers entiers compris), sans doublon.
    public static func rows(under nodes: [Node], in rows: [FileRow]) -> [FileRow] {
        rows.filter { row in
            nodes.contains { node in
                node.diskUUID == row.diskUUID
                    && (node.relativePath.isEmpty || row.path == node.relativePath
                        || row.path.hasPrefix(node.relativePath + "/"))
            }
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
            .map {
                $1.root.node(id: $0, name: $1.name, disk: ($0, $1.name), relative: "")
            }
            .sorted { $0.name < $1.name }
    }
}
