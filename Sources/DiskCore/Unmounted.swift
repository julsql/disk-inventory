import Foundation

/// Volume d'un disque externe branché mais non monté.
public struct UnmountedVolume: Identifiable, Hashable, Sendable {
    /// Identifiant du périphérique, par exemple `disk4s2`.
    public let id: String
    public let name: String
    public let size: Int64

    /// Volumes techniques qu'il n'y a pas lieu de proposer.
    private static let hidden: Set<String> = ["EFI", "Preboot", "Recovery", "VM", "Update"]

    public static func list() -> [UnmountedVolume] {
        parse(
            external: diskutil(["list", "-plist", "external"]),
            physical: diskutil(["list", "-plist", "external", "physical"]))
    }

    /// `physical` sert à écarter les images disque, présentes dans `external`.
    static func parse(external: Data, physical: Data) -> [UnmountedVolume] {
        func disks(_ data: Data) -> [[String: Any]] {
            let plist = try? PropertyListSerialization.propertyList(from: data, format: nil)
            return (plist as? [String: Any])?["AllDisksAndPartitions"] as? [[String: Any]] ?? []
        }
        func children(_ disk: [String: Any], _ key: String) -> [[String: Any]] {
            disk[key] as? [[String: Any]] ?? []
        }
        func identifier(_ entry: [String: Any]) -> String {
            entry["DeviceIdentifier"] as? String ?? ""
        }
        let real = disks(physical)
        let realIDs = Set(real.flatMap { [$0] + children($0, "Partitions") }.map(identifier))

        var candidates = real.flatMap { disk in
            // Disque formaté sans table de partitions.
            children(disk, "Partitions").isEmpty ? [disk] : children(disk, "Partitions")
        }
        candidates += disks(external)
            .filter { disk in
                children(disk, "APFSPhysicalStores").contains { realIDs.contains(identifier($0)) }
            }
            .flatMap { children($0, "APFSVolumes") }

        return candidates.compactMap { entry in
            guard let name = entry["VolumeName"] as? String, !hidden.contains(name),
                  (entry["MountPoint"] as? String ?? "").isEmpty else { return nil }
            return UnmountedVolume(
                id: identifier(entry), name: name,
                size: (entry["Size"] as? NSNumber)?.int64Value ?? 0)
        }
    }

    public func mount() throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/sbin/diskutil")
        process.arguments = ["mount", id]
        let output = Pipe()
        process.standardOutput = output
        process.standardError = output
        try process.run()
        let data = output.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        if process.terminationStatus != 0 {
            throw ScanError(message: String(decoding: data, as: UTF8.self)
                .trimmingCharacters(in: .whitespacesAndNewlines))
        }
    }

    private static func diskutil(_ arguments: [String]) -> Data {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/sbin/diskutil")
        process.arguments = arguments
        let output = Pipe()
        process.standardOutput = output
        guard (try? process.run()) != nil else { return Data() }
        let data = output.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        return data
    }
}
