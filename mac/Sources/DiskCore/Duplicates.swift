import Foundation

public struct DuplicateLocation: Hashable, Sendable {
    public let diskUUID: String
    public let diskName: String
    /// Chemin depuis la racine du disque (vide pour la racine).
    public let path: String
    /// Nombre de fichiers du groupe présents à cet emplacement.
    public let matched: Int
}

public struct DuplicateGroup: Identifiable, Hashable, Sendable {
    public enum Kind: Sendable {
        /// Dossiers au contenu identique.
        case folders
        /// Dossier dont chaque fichier existe aussi ailleurs, mais pas dans un dossier identique.
        case covered
        case files
    }

    public let id: String
    public let kind: Kind
    public let name: String
    /// Taille d'un exemplaire.
    public let size: Int64
    public let files: Int
    /// Exemplaires identiques ; pour `covered`, le dossier puis les dossiers qui ont les copies.
    public let locations: [DuplicateLocation]

    public var reclaimable: Int64 {
        kind == .covered ? size : size * Int64(locations.count - 1)
    }
}

public struct DuplicateReport: Sendable {
    public var folders: [DuplicateGroup] = []
    public var covered: [DuplicateGroup] = []
    public var files: [DuplicateGroup] = []

    public init() {}
}

public enum Duplicates {
    private final class Folder {
        let path: String
        let name: String
        let disk: Int
        var folders: [String: Folder] = [:]
        var direct: [Int] = []
        /// Fichiers non vides du sous-arbre.
        var all: [Int] = []
        var size: Int64 = 0
        /// Somme des hashs : indépendante de l'ordre et des noms.
        var sums: (UInt64, UInt64) = (0, 0)
        /// Faux si un fichier illisible empêche de comparer le contenu.
        var complete = true

        init(path: String, name: String, disk: Int) {
            self.path = path
            self.name = name
            self.disk = disk
        }

        var children: [Folder] { folders.values.sorted { $0.path < $1.path } }

        func contains(_ other: String) -> Bool {
            path.isEmpty || other == path || other.hasPrefix(path + "/")
        }
    }

    private struct Signature: Hashable {
        let disk: Int
        let count: Int
        let size: Int64
        let first: UInt64
        let second: UInt64
    }

    private struct Content: Hashable {
        let disk: Int
        let hash: String
    }

    /// - Parameter sameDisk: ne compte que les exemplaires présents sur un même disque.
    public static func find(_ rows: [FileRow], sameDisk: Bool) -> DuplicateReport {
        var disks: [(uuid: String, name: String)] = []
        var roots: [String: Folder] = [:]
        var diskOf = [Int](repeating: 0, count: rows.count)
        for (index, row) in rows.enumerated() {
            let root = roots[row.diskUUID] ?? Folder(path: "", name: row.diskName, disk: disks.count)
            if roots[row.diskUUID] == nil {
                roots[row.diskUUID] = root
                disks.append((row.diskUUID, row.diskName))
            }
            diskOf[index] = root.disk
            var folder = root
            for part in row.path.split(separator: "/").dropLast().map(String.init) {
                let next = folder.folders[part] ?? Folder(
                    path: folder.path.isEmpty ? part : "\(folder.path)/\(part)", name: part,
                    disk: root.disk)
                folder.folders[part] = next
                folder = next
            }
            folder.direct.append(index)
        }

        var contents: [Content: [Int]] = [:]
        for (index, row) in rows.enumerated() where row.size > 0 && !row.hash.isEmpty {
            contents[Content(disk: sameDisk ? diskOf[index] : 0, hash: row.hash), default: []]
                .append(index)
        }

        var candidates: [Signature: [Folder]] = [:]
        func measure(_ folder: Folder) {
            for child in folder.children {
                measure(child)
                folder.all += child.all
                folder.size += child.size
                folder.sums.0 &+= child.sums.0
                folder.sums.1 &+= child.sums.1
                folder.complete = folder.complete && child.complete
            }
            for index in folder.direct where rows[index].size > 0 {
                let hash = rows[index].hash
                if hash.isEmpty {
                    folder.complete = false
                    continue
                }
                folder.all.append(index)
                folder.size += rows[index].size
                folder.sums.0 &+= UInt64(hash.prefix(16), radix: 16) ?? 0
                folder.sums.1 &+= UInt64(hash.dropFirst(16).prefix(16), radix: 16) ?? 0
            }
            guard folder.complete, folder.all.count > 1 else { return }
            let signature = Signature(
                disk: sameDisk ? folder.disk : 0, count: folder.all.count, size: folder.size,
                first: folder.sums.0, second: folder.sums.1)
            candidates[signature, default: []].append(folder)
        }
        let sorted = roots.values.sorted { $0.disk < $1.disk }
        sorted.forEach(measure)

        func location(_ folder: Folder, matched: Int) -> DuplicateLocation {
            DuplicateLocation(
                diskUUID: disks[folder.disk].uuid, diskName: disks[folder.disk].name,
                path: folder.path, matched: matched)
        }

        // Des plus gros aux plus petits : un groupe déjà expliqué par ses parents est ignoré.
        var report = DuplicateReport()
        var twins: [Int: [Folder]] = [:]
        func inside(_ path: String, _ disk: Int) -> Bool {
            twins[disk]?.contains { $0.contains(path) } ?? false
        }
        let ordered = candidates.values
            .map { group in
                // Un dossier qui ne contient qu'un sous-dossier a la même signature : on garde le parent.
                group.filter { folder in
                    !group.contains {
                        $0 !== folder && $0.disk == folder.disk && $0.contains(folder.path)
                    }
                }
                .sorted { ($0.disk, $0.path) < ($1.disk, $1.path) }
            }
            .filter { $0.count > 1 }
            .sorted {
                ($0[0].size, $0[0].all.count, $1[0].disk, $1[0].path)
                    > ($1[0].size, $1[0].all.count, $0[0].disk, $0[0].path)
            }
        for group in ordered {
            if group.allSatisfy({ inside($0.path, $0.disk) }) { continue }
            let first = group[0]
            report.folders.append(DuplicateGroup(
                id: "d\(first.disk)/\(first.path)", kind: .folders,
                name: first.path.isEmpty ? disks[first.disk].name : first.name, size: first.size,
                files: first.all.count,
                locations: group.map { location($0, matched: $0.all.count) }))
            for folder in group { twins[folder.disk, default: []].append(folder) }
        }

        func cover(_ folder: Folder) {
            if twins[folder.disk]?.contains(where: { $0 === folder }) == true { return }
            if !folder.path.isEmpty, folder.complete, folder.all.count > 1,
               let found = copies(of: folder) {
                report.covered.append(DuplicateGroup(
                    id: "c\(folder.disk)/\(folder.path)", kind: .covered, name: folder.name,
                    size: folder.size, files: folder.all.count,
                    locations: [location(folder, matched: folder.all.count)] + found))
                return
            }
            folder.children.forEach(cover)
        }

        /// Dossiers contenant les copies, ou nil si un fichier n'en a aucune hors du dossier.
        func copies(of folder: Folder) -> [DuplicateLocation]? {
            var places: [Int: [String: Set<String>]] = [:]
            for index in folder.all {
                let key = Content(disk: sameDisk ? folder.disk : 0, hash: rows[index].hash)
                var found = false
                for other in contents[key] ?? [] {
                    let path = rows[other].path
                    if diskOf[other] == folder.disk && folder.contains(path) { continue }
                    found = true
                    let parent = path.lastIndex(of: "/").map { String(path[..<$0]) } ?? ""
                    places[diskOf[other], default: [:]][parent, default: []].insert(rows[index].hash)
                }
                if !found { return nil }
            }
            return places
                .flatMap { disk, folders in
                    folders.map { path, hashes in
                        DuplicateLocation(
                            diskUUID: disks[disk].uuid, diskName: disks[disk].name, path: path,
                            matched: hashes.count)
                    }
                }
                .sorted { ($1.matched, $0.diskName, $0.path) < ($0.matched, $1.diskName, $1.path) }
        }
        sorted.forEach(cover)
        report.covered.sort { ($0.size, $1.id) > ($1.size, $0.id) }

        for (content, indices) in contents where indices.count > 1 {
            if indices.allSatisfy({ inside(rows[$0].path, diskOf[$0]) }) { continue }
            let places = indices
                .map { index in
                    DuplicateLocation(
                        diskUUID: rows[index].diskUUID, diskName: rows[index].diskName,
                        path: rows[index].path, matched: 1)
                }
                .sorted { ($0.diskName, $0.path) < ($1.diskName, $1.path) }
            report.files.append(DuplicateGroup(
                id: "f\(content.disk)/\(content.hash)", kind: .files, name: rows[indices[0]].name,
                size: rows[indices[0]].size, files: 1, locations: places))
        }
        report.files.sort { ($0.reclaimable, $1.id) > ($1.reclaimable, $0.id) }
        return report
    }
}
