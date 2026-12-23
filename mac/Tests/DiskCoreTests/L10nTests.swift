import XCTest

@testable import DiskCore

/// Aucun texte ne doit rester en français sur un Mac en anglais.
final class L10nTests: XCTestCase {
    private let root = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()

    private func english() throws -> [String: String] {
        let url = root.appendingPathComponent("assets/en.lproj/Localizable.strings")
        return try XCTUnwrap(NSDictionary(contentsOf: url) as? [String: String])
    }

    func testEveryTranslatedStringExistsInEnglish() throws {
        let table = try english()
        let call = try NSRegularExpression(pattern: #"\btr\(\s*"((?:[^"\\]|\\.)*)""#)
        let sources = root.appendingPathComponent("Sources")
        var keys: [String] = []
        for case let file as URL in FileManager.default.enumerator(
            at: sources, includingPropertiesForKeys: nil)! where file.pathExtension == "swift" {
            let code = try String(contentsOf: file, encoding: .utf8)
            for match in call.matches(in: code, range: NSRange(code.startIndex..., in: code)) {
                keys.append(String(code[Range(match.range(at: 1), in: code)!])
                    .replacingOccurrences(of: "\\n", with: "\n"))
            }
        }
        XCTAssertGreaterThan(keys.count, 100)
        XCTAssertEqual(keys.filter { table[$0] == nil }, [])
    }

    func testEveryEnumTitleExistsInEnglishWithSamePlaceholders() throws {
        let table = try english()
        let titles = Category.allCases.map(\.rawValue) + CopyFilter.allCases.map(\.rawValue)
        XCTAssertEqual(titles.filter { table[$0] == nil }, [])
        for (french, translation) in table {
            XCTAssertEqual(
                french.components(separatedBy: "%@").count,
                translation.components(separatedBy: "%@").count, french)
        }
    }
}
