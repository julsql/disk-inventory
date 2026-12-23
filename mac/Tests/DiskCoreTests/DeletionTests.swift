import XCTest

@testable import DiskCore

final class DeletionTests: XCTestCase {
    private var temp: URL!
    private var database: Database!
    private var trashed: [String] = []

    override func setUpWithError() throws {
        temp = FileManager.default.temporaryDirectory
            .appendingPathComponent("diskdel-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: temp, withIntermediateDirectories: true)
        database = try Database(url: temp.appendingPathComponent("db.sqlite"))
    }

    override func tearDownWithError() throws {
        database = nil
        try FileManager.default.removeItem(at: temp)
    }

    private func write(_ path: String, _ content: String) throws {
        let url = temp.appendingPathComponent(path)
        try FileManager.default.createDirectory(
            at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data(content.utf8).write(to: url)
    }

    private func scan(_ name: String) async throws {
        let volume = Volume(
            uuid: name, name: name, filesystem: "test", capacity: 1, free: 1,
            root: temp.appendingPathComponent(name))
        _ = try await Scanner(database: database).scan(volume, currentUUID: { _ in name })
    }

    private func delete(_ path: String, mounted: [String] = ["A"]) throws {
        let roots = Dictionary(
            uniqueKeysWithValues: mounted.map { ($0, temp.appendingPathComponent($0)) })
        try database.delete(disk: "A", path: path, roots: roots) {
            trashed.append($0.lastPathComponent)
            try FileManager.default.removeItem(at: $0)
        }
    }

    func testDeletesADuplicateFolderButNeverTheLastOne() async throws {
        try write("A/x/1", "un")
        try write("A/x/2", "deux")
        try write("A/y/1", "un")
        try write("A/y/2", "deux")
        try await scan("A")
        try delete("x")
        XCTAssertEqual(try database.allFiles().map(\.path), ["y/1", "y/2"])
        XCTAssertThrowsError(try delete("y"))
        XCTAssertThrowsError(try delete(""))
        XCTAssertEqual(trashed, ["x"])
    }

    func testRefusesAFolderChangedSinceTheScan() async throws {
        try write("A/x/1", "un")
        try write("A/y/1", "un")
        try await scan("A")
        try write("A/x/nouveau", "pas inventorié")
        XCTAssertThrowsError(try delete("x"))
        XCTAssertEqual(trashed, [])
    }

    func testTheOtherCopyMustBePluggedAndStillThere() async throws {
        try write("A/1", "un")
        try write("B/1", "un")
        try await scan("A")
        try await scan("B")
        XCTAssertThrowsError(try delete("1"))
        try FileManager.default.removeItem(at: temp.appendingPathComponent("B/1"))
        XCTAssertThrowsError(try delete("1", mounted: ["A", "B"]))
        try write("B/1", "un")
        try await scan("B")
        try delete("1", mounted: ["A", "B"])
        XCTAssertEqual(trashed, ["1"])
    }
}
