import DiskCore
import SwiftUI

struct UpdateView: View {
    @Environment(AppModel.self) private var model
    let release: Release

    private var notes: AttributedString {
        let options = AttributedString.MarkdownParsingOptions(
            interpretedSyntax: .inlineOnlyPreservingWhitespace)
        return (try? AttributedString(markdown: release.notes, options: options))
            ?? AttributedString(release.notes)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("La version \\(release.version) est disponible").font(.title2.bold())
            Text("Version installée : \\(Updater.currentVersion)").foregroundStyle(.secondary)
            ScrollView {
                Text(notes)
                    .textSelection(.enabled)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
            if model.isBusy {
                Text("Un scan ou une copie est en cours : la mise à jour sera possible à la fin.")
                    .foregroundStyle(.orange)
            }
            HStack {
                if model.isUpdating {
                    ProgressView().controlSize(.small)
                    Text("Téléchargement et installation…")
                }
                Spacer()
                Button("Plus tard") { model.showUpdate = false }
                    .keyboardShortcut(.cancelAction)
                Button("Télécharger et mettre à jour") { model.installUpdate() }
                    .keyboardShortcut(.defaultAction)
                    .disabled(model.isBusy)
            }
            .disabled(model.isUpdating)
        }
        .padding(20)
        .frame(width: 460, height: 360)
        .interactiveDismissDisabled(model.isUpdating)
    }
}
