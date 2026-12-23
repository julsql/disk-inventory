import XCTest
@testable import DiskCore

final class AppLanguageTests: XCTestCase {
    func testChoiceIsSavedAndCanReturnToSystem() throws {
        let name = "disk-inventory-tests-language"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: name))
        defer { defaults.removePersistentDomain(forName: name) }
        XCTAssertEqual(AppLanguage.current(defaults), .system)
        AppLanguage.fr.save(defaults)
        XCTAssertEqual(AppLanguage.current(defaults), .fr)
        XCTAssertEqual(defaults.persistentDomain(forName: name)?["AppleLanguages"] as? [String], ["fr"])
        AppLanguage.system.save(defaults)
        XCTAssertNil(defaults.persistentDomain(forName: name)?["AppleLanguages"])
    }
}
