import XCTest

@testable import DiskCore

final class DiskCoreTests: XCTestCase {
    private var temp: URL!
    private var database: Database!

    override func setUpWithError() throws {
        temp = FileManager.default.temporaryDirectory
            .appendingPathComponent("diskinv-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: temp, withIntermediateDirectories: true)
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

    private func write(_ disk: String, _ path: String, _ content: String) throws {
        let url = temp.appendingPathComponent("\(disk)/\(path)")
        try FileManager.default.createDirectory(
            at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data(content.utf8).write(to: url)
    }

    @discardableResult
    private func scan(_ name: String, verify: Bool = false) async throws -> ScanReport {
        try await Scanner(database: database)
            .scan(volume(name), verify: verify, currentUUID: { _ in name })
    }

    private func id(_ name: String) throws -> Int64 {
        try XCTUnwrap(database.disks().first { $0.name == name }).id
    }

    func testHashIsSHA256() throws {
        try write("A", "abc.txt", "abc")
        XCTAssertEqual(
            try FileHasher.sha256(of: temp.appendingPathComponent("A/abc.txt")),
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")
    }

    func testExcludesNoise() async throws {
        try write("A", ".DS_Store", "x")
        try write("A", "._photo.jpg", "x")
        try write("A", ".Trashes/old.txt", "x")
        try write("A", "Lib.photoslibrary/resources/derivatives/t.jpg", "x")
        try write("A", "Lib.photoslibrary/originals/p.jpg", "x")
        try write("A", ".hidden", "x")
        let report = try await scan("A")
        XCTAssertEqual(report.files, 2)
    }

    func testCompareAndRedundancy() async throws {
        try write("A", "same.txt", "same")
        try write("A", "moved.txt", "moved")
        try write("A", "only-a.txt", "only a")
        try write("A", "copy1.txt", "dup")
        try write("A", "copy2.txt", "dup")
        try write("A", "conflict.txt", "version a")
        try write("A", "empty", "")
        try write("B", "same.txt", "same")
        try write("B", "folder/moved.txt", "moved")
        try write("B", "conflict.txt", "version b")
        try await scan("A")
        try await scan("B")
        let (a, b) = (try id("A"), try id("B"))

        XCTAssertEqual(
            try database.compare(a, b, .onlyFirst).map(\.path),
            ["conflict.txt", "copy1.txt", "copy2.txt", "only-a.txt"])
        XCTAssertEqual(try database.compare(a, b, .onlySecond).map(\.path), ["conflict.txt"])
        XCTAssertEqual(
            try database.compare(a, b, .common).map(\.note), ["folder/moved.txt", "same.txt"])
        XCTAssertEqual(try database.compare(a, b, .conflicts).map(\.path), ["conflict.txt"])
        XCTAssertEqual(try database.duplicates(disk: nil).map(\.name), ["copy1.txt", "copy2.txt"])
        XCTAssertEqual(try database.underReplicated(disk: a, minimumDisks: 2).count, 4)
        XCTAssertEqual(try database.underReplicated(disk: nil, minimumDisks: 2).count, 5)
    }

    func testCopyCountsFilterAndTree() async throws {
        try write("A", "solo/one.jpg", "one")
        try write("A", "mix/two.txt", "two")
        try write("A", "mix/local.txt", "local")
        try write("A", "mix/local bis.txt", "local")
        try write("B", "two.txt", "two")
        try await scan("A")
        try await scan("B")
        let rows = try database.allFiles()

        var filter = FileFilter()
        filter.copies = .none
        // Un doublon sur le même disque reste « sans copie ».
        let unsaved = ["local bis.txt", "local.txt", "one.jpg"]
        XCTAssertEqual(filter.apply(rows).map(\.name).sorted(), unsaved)
        XCTAssertEqual(
            try database.underReplicated(disk: nil, minimumDisks: 2).map(\.name).sorted(), unsaved)
        filter.copies = .all

        var type = TypeFilter()
        XCTAssertEqual(type.formats(in: rows).map(\.name), ["txt", "jpg"])
        type.category = .photos
        XCTAssertEqual(type.apply(rows).map(\.name), ["one.jpg"])
        type.category = .all
        type.format = "txt"
        XCTAssertEqual(type.apply(rows).count, 4)

        let diskA = try XCTUnwrap(Tree.build(rows).first { $0.name == "A" })
        let folders = try XCTUnwrap(diskA.children)
        XCTAssertEqual(folders.first { $0.name == "solo" }?.status, "Aucune copie")
        XCTAssertEqual(
            folders.first { $0.name == "mix" }?.status, "2 sur 3 sans copie")
        XCTAssertEqual(diskA.alone, 3)
        XCTAssertEqual(
            Tree.build(rows).first { $0.name == "B" }?.status, "Tout est copié (2 disques)")

        let solo = try XCTUnwrap(folders.first { $0.name == "solo" })
        let file = try XCTUnwrap(solo.children?.first)
        XCTAssertEqual(file.path, "/Volumes/A/solo/one.jpg")
        XCTAssertEqual(file.relativePath, "solo/one.jpg")
        XCTAssertEqual(
            Tree.selected([solo.id, file.id], in: [diskA]).map(\.path),
            ["/Volumes/A/solo", "/Volumes/A/solo/one.jpg"])
    }

    func testExportImportKeepsMostRecentScan() async throws {
        try write("A", "one.txt", "one")
        try await scan("A")
        let export = temp.appendingPathComponent("export.inventaire")
        try database.export(to: export)

        let other = try Database(url: temp.appendingPathComponent("other.sqlite"))
        XCTAssertEqual(try other.importInventory(from: export).added, ["A"])
        XCTAssertEqual(try other.allFiles().map(\.name), ["one.txt"])
        XCTAssertEqual(try other.importInventory(from: export).skipped, ["A"])

        try write("A", "two.txt", "two")
        try await scan("A")
        try database.export(to: export)
        XCTAssertEqual(try other.importInventory(from: export, busy: ["A"]).skipped, ["A"])
        XCTAssertEqual(try other.importInventory(from: export).updated, ["A"])
        XCTAssertEqual(try other.allFiles().count, 2)

        try database.execute("UPDATE disks SET status='interrompu', last_scan_at=1e12")
        try database.export(to: export)
        XCTAssertEqual(try other.importInventory(from: export).skipped, ["A"])
    }

    func testImportRejectsInvalidFile() throws {
        try write("A", "junk.inventaire", "ceci n'est pas une base")
        let junk = temp.appendingPathComponent("A/junk.inventaire")
        XCTAssertThrowsError(try database.importInventory(from: junk))
        XCTAssertThrowsError(
            try database.importInventory(from: temp.appendingPathComponent("absent")))
    }

    func testReleaseParsingAndVersions() {
        func json(_ url: String) -> Data {
            Data("""
                {"tag_name": "1.2.0", "html_url": "https://github.com/o/r/releases/tag/1.2.0",
                 "assets": [{"name": "App.zip", "browser_download_url": "\(url)"}]}
                """.utf8)
        }
        XCTAssertEqual(
            Release.parse(json("https://github.com/o/r/App.zip"))?.version, "1.2.0")
        XCTAssertNil(Release.parse(json("https://example.com/App.zip")))
        XCTAssertTrue(Release.isNewer("1.10.0", than: "1.9"))
        XCTAssertFalse(Release.isNewer("1.0.0", than: "1.0"))
        XCTAssertFalse(Release.isNewer("1.0", than: "1.1"))
    }

    func testReleaseNotesAreSimplified() {
        let hash = String(repeating: "a", count: 40)
        XCTAssertEqual(
            Release.clean("## Nouveautés\r\n* export (\(hash))\r\n<img src=\"x\">\r\n"),
            "**Nouveautés**\n• export")
    }

    func testCrashReportKeepsStackAndHidesHome() throws {
        let ips = """
            {"app_name":"Inventaire","app_version":"1.0.0","os_version":"macOS 27"}
            {"exception":{"type":"EXC_BREAKPOINT","signal":"SIGTRAP"},"faultingThread":0,
             "asi":{"lib":["Fatal error in /Users/moi/x"]},"usedImages":[{"name":"Inventaire"}],
             "threads":[{"frames":[{"imageIndex":0,"symbol":"boom()"}]}]}
            """
        let report = try XCTUnwrap(CrashReport.parse(ips, home: "/Users/moi"))
        XCTAssertEqual(report.location, "boom()")
        XCTAssertEqual(report.error, "EXC_BREAKPOINT SIGTRAP : Fatal error in ~/x")
        XCTAssertTrue(report.summary.contains("0 Inventaire boom()"))
        XCTAssertFalse(report.summary.contains("/Users/moi"))

        let long = CrashReport(
            version: "1.0.0", system: "macOS", error: "e", location: "",
            trace: "haut " + String(repeating: "x", count: 4000))
        let trace = try XCTUnwrap(long.payload(comment: "clic")["trace"])
        XCTAssertEqual(trace.count, 3000)
        XCTAssertTrue(trace.hasPrefix("haut"))
        XCTAssertTrue(trace.hasSuffix("Commentaire : clic"))
        XCTAssertNil(CrashReport.parse("pas un rapport"))
    }

    func testRescanIsIncrementalAndPurgesDeletedFiles() async throws {
        try write("A", "keep.txt", "keep")
        try write("A", "gone.txt", "gone")
        try await scan("A")
        try FileManager.default.removeItem(at: temp.appendingPathComponent("A/gone.txt"))
        let report = try await scan("A")
        XCTAssertEqual(report.hashed, 0)
        XCTAssertEqual(report.removed, 1)
        XCTAssertEqual(try database.search("").map(\.name), ["keep.txt"])
    }

    func testVerifyFlagsSilentCorruption() async throws {
        try write("A", "photo.raw", "original")
        let url = temp.appendingPathComponent("A/photo.raw")
        let date = Date(timeIntervalSince1970: 1_000_000)
        try FileManager.default.setAttributes([.modificationDate: date], ofItemAtPath: url.path)
        try await scan("A")
        let hash = try database.search("photo")[0].hash
        try write("A", "photo.raw", "0riginal")
        try FileManager.default.setAttributes([.modificationDate: date], ofItemAtPath: url.path)
        let report = try await scan("A", verify: true)
        XCTAssertEqual(report.corrupted, 1)
        XCTAssertEqual(try database.problems().map(\.note), ["CORROMPU"])
        XCTAssertEqual(try database.search("photo")[0].hash, hash)
    }

    func testUnreadableRootKeepsInventory() async throws {
        try write("A", "keep.txt", "keep")
        try await scan("A")
        try FileManager.default.removeItem(at: temp.appendingPathComponent("A"))
        do {
            try await scan("A")
            XCTFail("le scan d'une racine absente doit échouer")
        } catch {}
        XCTAssertEqual(try database.search("keep").count, 1)
        XCTAssertEqual(try database.disks()[0].status, "interrompu")
    }

    func testSearchEscapesWildcards() async throws {
        try write("A", "100%.txt", "a")
        try write("A", "1000.txt", "b")
        try await scan("A")
        XCTAssertEqual(try database.search("100%").map(\.name), ["100%.txt"])
    }
}
