import Foundation

/// Langue choisie dans l'app ; elle s'applique au lancement suivant.
public enum AppLanguage: String, CaseIterable, Sendable {
    case system, fr, en

    private static let key = "language"

    public static func current(_ defaults: UserDefaults = .standard) -> AppLanguage {
        defaults.string(forKey: key).flatMap(AppLanguage.init) ?? .system
    }

    public func save(_ defaults: UserDefaults = .standard) {
        defaults.set(rawValue, forKey: Self.key)
        // `AppleLanguages` propre à l'app : textes, menus système, dates et tailles.
        if self == .system {
            defaults.removeObject(forKey: "AppleLanguages")
        } else {
            defaults.set([rawValue], forKey: "AppleLanguages")
        }
    }
}
