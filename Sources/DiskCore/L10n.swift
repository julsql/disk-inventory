import Foundation

/// Traduit un texte français dans la langue de l'app : anglais sur un Mac en anglais, sinon
/// français. La clé est le texte français, chaque `%@` recevant un argument.
public func tr(_ french: String, _ arguments: Any...) -> String {
    let format = Bundle.main.localizedString(forKey: french, value: french, table: nil)
    if arguments.isEmpty { return format }
    return String(format: format, arguments: arguments.map { "\($0)" as NSString })
}
