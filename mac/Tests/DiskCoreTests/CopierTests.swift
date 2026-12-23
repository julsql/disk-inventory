import XCTest

@testable import DiskCore

final class CopierTests: XCTestCase {
    private var temp: URL!
    private var database: Database!

    override func setUpWithError() throws {
        temp = FileManager.default.temporaryDirectory
            .appendingPathComponent("diskcopy-\(UUID().uuidString)")
        try FileManager.default.createDirectory(
            at: temp.appendingPathComponent("B"), withIntermediateDirectories: true)
        database = try Database(url: temp.appendingPathComponent("db.sqlite"))
    }

    override func tearDownWithError() throws {
        database = nil
        try FileManager.default.removeItem(at: temp)
    }

    private func volume(_ name: String) -> Volume {
        Volume(uuid: name, name: name, filesystem: "test", capacity: 100, free: 50,
               root: temp.appendingPathComponent(name))
    }

    private func url(_ path: String) -> URL { temp.appendingPathComponent(path) }

    private func write(_ path: String, _ content: String) throws {
        try FileManager.default.createDirectory(
            at: url(path).deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data(content.utf8).write(to: url(path))
    }

    private func read(_ path: String) throws -> String {
        String(decoding: try Data(contentsOf: url(path)), as: UTF8.self)
    }

    private func job(skipExisting: Bool = false) async throws -> CopyJob {
        _ = try await Scanner(database: database).scan(volume("A"), currentUUID: { _ in "A" })
        try database.createCopy(
            database.allFiles(), to: volume("B"), folder: "/Sauvegarde/",
            skipExisting: skipExisting)
        return try database.copyJobs()[0]
    }

    private func run(_ job: CopyJob) async throws {
        try await Copier(database: database).run(
            job, source: volume("A"), destination: volume("B"),
            currentUUID: { $0.lastPathComponent })
    }

    func testCopiesFoldersAndUpdatesRedundancy() async throws {
        try write("A/photos/été/one.txt", "one")
        try write("A/two.txt", "two")
        try await run(job())
        XCTAssertEqual(try read("B/Sauvegarde/photos/été/one.txt"), "one")
        let done = try database.copyJobs()[0]
        XCTAssertEqual([done.copied, done.failed, done.pending], [2, 0, 0])
        XCTAssertEqual(done.status, .done)
        XCTAssertEqual(try database.underReplicated(disk: nil, minimumDisks: 2), [])
    }

    func testResumesPartialFile() async throws {
        try write("A/big.txt", "0123456789")
        let pending = try await job()
        try write("B/Sauvegarde/\(Copier.partialName(for: "big.txt"))", "01234")
        try await run(pending)
        XCTAssertEqual(try read("B/Sauvegarde/big.txt"), "0123456789")
    }

    func testDamagedPartialFileIsCopiedAgain() async throws {
        try write("A/big.txt", "0123456789")
        let pending = try await job()
        try write("B/Sauvegarde/\(Copier.partialName(for: "big.txt"))", "XXXXX")
        try await run(pending)
        XCTAssertEqual(try read("B/Sauvegarde/big.txt"), "0123456789")
    }

    func testFailuresAreListedWithoutOverwritingAndCanBeRetried() async throws {
        try write("A/gone.txt", "gone")
        try write("A/kept.txt", "kept")
        try write("A/ok.txt", "ok")
        let pending = try await job()
        try FileManager.default.removeItem(at: url("A/gone.txt"))
        try write("B/Sauvegarde/kept.txt", "autre contenu")
        try await run(pending)
        XCTAssertEqual(try database.copyFailures().map(\.path), ["gone.txt", "kept.txt"])
        XCTAssertEqual(try read("B/Sauvegarde/kept.txt"), "autre contenu")
        XCTAssertEqual(try read("B/Sauvegarde/ok.txt"), "ok")

        try write("A/gone.txt", "gone")
        try database.retryCopy(pending.id)
        try await run(database.copyJobs()[0])
        XCTAssertEqual(try database.copyFailures().map(\.path), ["kept.txt"])
    }

    func testDisconnectionKeepsFilesPending() async throws {
        try write("A/one.txt", "one")
        let pending = try await job()
        do {
            try await Copier(database: database).run(
                pending, source: volume("A"), destination: volume("B"),
                currentUUID: { $0.lastPathComponent == "A" ? "A" : nil })
            XCTFail("la copie doit s'arrêter")
        } catch is CopyDisconnected {}
        XCTAssertEqual(try database.copyJobs()[0].pending, 1)
        XCTAssertEqual(try database.copyFailures(), [])
    }

    func testSkipsContentAlreadyOnDestination() async throws {
        try write("A/one.txt", "same")
        try write("B/ailleurs/copie.txt", "same")
        _ = try await Scanner(database: database).scan(volume("B"), currentUUID: { _ in "B" })
        _ = try await Scanner(database: database).scan(volume("A"), currentUUID: { _ in "A" })
        let rows = try database.allFiles().filter { $0.diskUUID == "A" }
        try database.createCopy(rows, to: volume("B"), folder: "", skipExisting: true)
        try await run(database.copyJobs()[0])
        XCTAssertEqual(try database.copyJobs()[0].skipped, 1)
        XCTAssertFalse(FileManager.default.fileExists(atPath: url("B/one.txt").path))
    }

    func testFolderSelectionIncludesSubfolders() async throws {
        try write("A/dir/sub/one.txt", "one")
        try write("A/dir/two.txt", "two")
        try write("A/dirty.txt", "three")
        _ = try await Scanner(database: database).scan(volume("A"), currentUUID: { _ in "A" })
        let rows = try database.allFiles()
        let folder = try XCTUnwrap(Tree.build(rows)[0].children?.first { $0.name == "dir" })
        let roots = Tree.build(rows)
        let sub = try XCTUnwrap(folder.children?.first { $0.name == "sub" })
        let visible = Tree.visible(roots, expanded: [roots[0].id, folder.id, sub.id])
        XCTAssertEqual(visible.first { $0.node.name == "one.txt" }?.depth, 3)
        XCTAssertEqual(Tree.visible(roots, expanded: []).count, 1)
        XCTAssertEqual(
            Tree.rows(under: [folder], in: rows).map(\.path).sorted(),
            ["dir/sub/one.txt", "dir/two.txt"])
    }
}
