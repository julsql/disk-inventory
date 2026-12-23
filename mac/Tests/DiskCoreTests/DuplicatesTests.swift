import XCTest
@testable import DiskCore

final class DuplicatesTests: XCTestCase {
    private func rows(_ files: [(String, String, String)]) -> [FileRow] {
        files.enumerated().map { index, file in
            FileRow(
                id: Int64(index), diskUUID: file.0, diskName: file.0, path: file.1,
                name: (file.1 as NSString).lastPathComponent, size: 10,
                hash: file.2.isEmpty ? "" : String(repeating: file.2, count: 64),
                modified: Date(), note: "", media: "", copies: 0, diskCount: 0)
        }
    }

    private func paths(_ group: DuplicateGroup) -> [String] { group.locations.map(\.path) }

    func testIdenticalFoldersHideTheirContent() {
        let report = Duplicates.find(rows([
            ("A", "photos/été/1.jpg", "1"), ("A", "photos/été/2.jpg", "2"),
            ("A", "sauvegarde/vacances/a.jpg", "1"), ("A", "sauvegarde/vacances/b.jpg", "2"),
        ]), sameDisk: true)
        XCTAssertEqual(report.folders.map(paths), [["photos", "sauvegarde"]])
        XCTAssertEqual(report.folders.first?.reclaimable, 20)
        XCTAssertTrue(report.files.isEmpty)
        XCTAssertTrue(report.covered.isEmpty)
    }

    func testFolderScatteredElsewhereIsCovered() {
        let report = Duplicates.find(rows([
            ("A", "vrac/1.jpg", "1"), ("A", "vrac/2.jpg", "2"),
            ("A", "x/1.jpg", "1"), ("A", "x/autre.jpg", "3"),
            ("A", "y/2.jpg", "2"), ("A", "y/autre.jpg", "4"),
        ]), sameDisk: true)
        XCTAssertTrue(report.folders.isEmpty)
        XCTAssertEqual(report.covered.map(paths), [["vrac", "x", "y"]])
        XCTAssertEqual(report.files.map(paths), [["vrac/1.jpg", "x/1.jpg"], ["vrac/2.jpg", "y/2.jpg"]])
    }

    func testCopiesOnOtherDisksCountOnlyInGlobalMode() {
        let files = rows([
            ("A", "p/1.jpg", "1"), ("A", "p/2.jpg", "2"),
            ("B", "q/1.jpg", "1"), ("B", "q/2.jpg", "2"),
        ])
        XCTAssertTrue(Duplicates.find(files, sameDisk: true).folders.isEmpty)
        let report = Duplicates.find(files, sameDisk: false)
        XCTAssertEqual(report.folders.map { $0.locations.map(\.diskName) }, [["A", "B"]])
    }

    func testUnreadableFileAndEmptyFiles() {
        let unreadable = Duplicates.find(rows([
            ("A", "p/1", "1"), ("A", "p/2", "2"), ("A", "p/3", ""),
            ("A", "q/1", "1"), ("A", "q/2", "2"),
        ]), sameDisk: true)
        XCTAssertTrue(unreadable.folders.isEmpty)
        XCTAssertEqual(unreadable.covered.map(paths), [["q", "p"]])
        XCTAssertTrue(Duplicates.find([], sameDisk: true).files.isEmpty)
    }
}
