import Foundation

public struct Volume: Identifiable, Hashable, Sendable {
    public let uuid: String
    public let name: String
    public let filesystem: String
    public let capacity: Int64
    public let free: Int64
    public let root: URL
    public var id: String { uuid }

    public init(
        uuid: String, name: String, filesystem: String, capacity: Int64, free: Int64, root: URL
    ) {
        self.uuid = uuid
        self.name = name
        self.filesystem = filesystem
        self.capacity = capacity
        self.free = free
        self.root = root
    }

    private static let keys: Set<URLResourceKey> = [
        .volumeUUIDStringKey, .volumeNameKey, .volumeLocalizedFormatDescriptionKey,
        .volumeTotalCapacityKey, .volumeAvailableCapacityKey,
    ]

    public static func read(at url: URL) -> Volume? {
        // URL neuve : resourceValues est mis en cache par instance.
        let fresh = URL(fileURLWithPath: url.path, isDirectory: true)
        guard let values = try? fresh.resourceValues(forKeys: keys),
              let uuid = values.volumeUUIDString else { return nil }
        return Volume(
            uuid: uuid,
            name: values.volumeName ?? url.lastPathComponent,
            filesystem: values.volumeLocalizedFormatDescription ?? "",
            capacity: Int64(values.volumeTotalCapacity ?? 0),
            free: Int64(values.volumeAvailableCapacity ?? 0),
            root: fresh)
    }

    /// Volumes branchés sous /Volumes, hors disque système et Recovery.
    public static func mounted() -> [Volume] {
        let urls = FileManager.default.mountedVolumeURLs(
            includingResourceValuesForKeys: nil, options: [.skipHiddenVolumes]) ?? []
        return urls
            .filter { $0.path.hasPrefix("/Volumes/") && $0.lastPathComponent != "Recovery" }
            .compactMap(read(at:))
            .sorted { $0.name < $1.name }
    }
}
