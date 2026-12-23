import XCTest

@testable import DiskCore

final class LocalSourceTests: XCTestCase {
    private var temp: URL!
    private var database: Database!

    override func setUpWithError() throws {
        temp = FileManager.default.temporaryDirectory
            .appendingPathComponent("disklocal-\(UUID().uuidString)")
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

    private func scan(_ volume: Volume) async throws {
        _ = try await Scanner(database: database)
            .scan(volume, currentUUID: { _ in volume.uuid })
    }

    private func folder(_ name: String) -> Volume {
        LocalSource.volume(for: temp.appendingPathComponent(name), name: name)
    }

    private func disk(_ name: String) -> Volume {
        Volume(uuid: name, name: name, filesystem: "test", capacity: 1, free: 1,
               root: temp.appendingPathComponent(name))
    }

    func testFoldersOfOneMacAreNotCopiesOfEachOther() async throws {
        try write("docs/a.txt", "same")
        try write("photos/b.txt", "same")
        try await scan(folder("docs"))
        try await scan(folder("photos"))
        XCTAssertEqual(try database.allFiles().map(\.diskCount), [1, 1])
        XCTAssertEqual(try database.underReplicated(disk: nil, minimumDisks: 2).count, 2)

        try write("usb/c.txt", "same")
        try await scan(disk("usb"))
        XCTAssertEqual(try database.allFiles().map(\.diskCount), [2, 2, 2])
        XCTAssertEqual(
            try database.allFiles().first { $0.name == "a.txt" }?.fullPath,
            folder("docs").root.appendingPathComponent("a.txt").path)
    }

    func testOverlappingFoldersAreRefused() throws {
        let existing = [folder("docs").uuid]
        XCTAssertThrowsError(
            try LocalSource.validate(temp.appendingPathComponent("docs/sub"), existing: existing))
        XCTAssertThrowsError(try LocalSource.validate(temp, existing: existing))
        XCTAssertThrowsError(
            try LocalSource.validate(URL(fileURLWithPath: "/Volumes/X"), existing: []))
        XCTAssertNoThrow(
            try LocalSource.validate(temp.appendingPathComponent("docs2"), existing: existing))
    }

    func testStatsByTypeRedundancyAndDuplicates() async throws {
        try write("A/one.jpg", "photo")
        try write("A/two.jpg", "photo")
        try write("A/notes.txt", "seul")
        try write("B/one.jpg", "photo")
        try await scan(disk("A"))
        try await scan(disk("B"))
        let stats = Stats.compute(try database.allFiles())
        XCTAssertEqual(stats.total.files, 4)
        XCTAssertEqual([stats.unsaved.files, stats.twice.files], [1, 3])
        XCTAssertEqual(stats.duplicates.files, 1)
        XCTAssertEqual(stats.categories.map(\.label), ["Photos", "Documents"])
        XCTAssertEqual(Stats.compute(try database.allFiles(), disk: "B").total.files, 1)
    }
}
