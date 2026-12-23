import Foundation

public struct Share: Identifiable, Hashable, Sendable {
    public let label: String
    public var files = 0
    public var size: Int64 = 0
    public var id: String { label }

    public init(label: String) { self.label = label }

    mutating func add(_ row: FileRow) {
        files += 1
        size += row.size
    }
}

public struct DiskShare: Identifiable, Sendable {
    public let id: String
    public var total: Share
    public var unsaved: Share
}

public struct Stats: Sendable {
    public var total = Share(label: tr("Total"))
    public var categories: [Share] = []
    public var formats: [Share] = []
    public var unsaved = Share(label: tr("Sur un seul disque"))
    public var twice = Share(label: tr("Sur 2 disques"))
    public var more = Share(label: tr("Sur 3 disques ou plus"))
    /// Fichiers vides ou illisibles : impossible de dire s'ils sont copiés.
    public var unknown = Share(label: tr("Vides ou illisibles"))
    /// Exemplaires en trop sur un même disque.
    public var duplicates = Share(label: tr("Doublons"))
    public var disks: [DiskShare] = []

    public init() {}

    /// - Parameter disk: limite les chiffres à un disque ; la redondance reste globale.
    public static func compute(_ rows: [FileRow], disk: String? = nil) -> Stats {
        var stats = Stats()
        var categories: [Category: Share] = [:]
        var formats: [String: Share] = [:]
        var disks: [String: DiskShare] = [:]
        var seen = Set<[String]>()
        for row in rows where disk == nil || row.diskUUID == disk {
            stats.total.add(row)
            let category = Category.of(row.name)
            categories[category, default: Share(label: tr(category.rawValue))].add(row)
            let format = TypeFilter.format(of: row.name)
            formats[format, default: Share(label: format.isEmpty ? tr("sans extension") : format)]
                .add(row)
            var share = disks[row.diskUUID] ?? DiskShare(
                id: row.diskUUID, total: Share(label: row.diskName),
                unsaved: Share(label: row.diskName))
            share.total.add(row)
            switch row.diskCount {
            case 0: stats.unknown.add(row)
            case 1:
                stats.unsaved.add(row)
                share.unsaved.add(row)
            case 2: stats.twice.add(row)
            default: stats.more.add(row)
            }
            disks[row.diskUUID] = share
            if row.diskCount > 0, !seen.insert([row.diskUUID, row.hash]).inserted {
                stats.duplicates.add(row)
            }
        }
        func largest(_ shares: [Share]) -> [Share] {
            shares.sorted { ($1.size, $0.label) < ($0.size, $1.label) }
        }
        stats.categories = largest(Array(categories.values))
        stats.formats = Array(largest(Array(formats.values)).prefix(10))
        stats.disks = disks.values.sorted { $0.total.label < $1.total.label }
        return stats
    }
}
