import AppKit
import DiskCore
import SwiftUI

extension CrashReport {
    static let endpoint = URL(string: "https://grafana.julsql.fr/crash-report")!
    private static let key = "lastCrashCheck"

    /// Crash survenu depuis le précédent lancement.
    static func sinceLastLaunch() -> CrashReport? {
        let defaults = UserDefaults.standard
        let previous = defaults.object(forKey: key) as? Date
        defaults.set(Date(), forKey: key)
        guard let previous,
              let process = Bundle.main.executableURL?.lastPathComponent else { return nil }
        return latest(process: process, since: previous)
    }
}

struct CrashView: View {
    @Environment(AppModel.self) private var model
    let report: CrashReport
    @State private var comment = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(tr("L'application s'est fermée de façon inattendue")).font(.title2.bold())
            Text(tr("Le %@. Voici ce qui sera envoyé au développeur, sans aucun nom de vos fichiers.", report.date.formatted(date: .long, time: .shortened)))
                .foregroundStyle(.secondary)
            ScrollView {
                Text(report.summary)
                    .font(.caption.monospaced())
                    .textSelection(.enabled)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
            TextField(tr("Que faisiez-vous à ce moment-là ? (facultatif)"), text: $comment)
                .textFieldStyle(.roundedBorder)
            HStack {
                Spacer()
                Button(tr("Ignorer")) { model.crash = nil }
                    .keyboardShortcut(.cancelAction)
                Button(tr("Envoyer au dev")) { model.send(report, comment: comment) }
                    .keyboardShortcut(.defaultAction)
            }
        }
        .padding(20)
        .frame(width: 480, height: 400)
    }
}
