import XCTest

@testable import DiskCore

final class UnmountedTests: XCTestCase {
    private func plist(_ disks: [[String: Any]]) throws -> Data {
        try PropertyListSerialization.data(
            fromPropertyList: ["AllDisksAndPartitions": disks], format: .xml, options: 0)
    }

    func testListsUnmountedVolumesOfPhysicalDisksOnly() throws {
        let physical: [[String: Any]] = [[
            "DeviceIdentifier": "disk4",
            "Partitions": [
                ["DeviceIdentifier": "disk4s1", "VolumeName": "EFI", "Size": 1],
                ["DeviceIdentifier": "disk4s2", "VolumeName": "LaCIE", "Size": 2],
                ["DeviceIdentifier": "disk4s3", "VolumeName": "Monté", "MountPoint": "/Volumes/M"],
                ["DeviceIdentifier": "disk4s4"],
            ],
        ]]
        func container(_ id: String, store: String) -> [String: Any] {
            [
                "DeviceIdentifier": id,
                "APFSPhysicalStores": [["DeviceIdentifier": store]],
                "APFSVolumes": [["DeviceIdentifier": "\(id)s1", "VolumeName": id, "Size": 3]],
            ]
        }
        let external = physical + [
            container("disk5", store: "disk4s4"), container("disk7", store: "disk6s1"),
        ]
        let found = UnmountedVolume.parse(
            external: try plist(external), physical: try plist(physical))
        XCTAssertEqual(found.map(\.name), ["LaCIE", "disk5"])
        XCTAssertEqual(found.map(\.id), ["disk4s2", "disk5s1"])
    }
}
