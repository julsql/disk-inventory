// swift-tools-version: 5.10
import PackageDescription

let package = Package(
    name: "DiskInventory",
    platforms: [.macOS(.v14)],
    targets: [
        .target(name: "DiskCore", linkerSettings: [.linkedLibrary("sqlite3")]),
        .executableTarget(name: "DiskInventory", dependencies: ["DiskCore"]),
        .executableTarget(name: "diskinv", dependencies: ["DiskCore"]),
        .testTarget(name: "DiskCoreTests", dependencies: ["DiskCore"]),
    ]
)
