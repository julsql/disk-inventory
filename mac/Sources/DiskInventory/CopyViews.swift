import DiskCore
import SwiftUI

/// Fichiers à copier, en attente du choix de la destination.
struct CopyRequest: Identifiable {
    let id = UUID()
    let rows: [FileRow]
}

struct CopySheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    let request: CopyRequest
    @State private var destination: String?
    @State private var folder = ""
    @State private var skipExisting = false

    private var sources: Set<String> { Set(request.rows.map(\.diskUUID)) }
    private var candidates: [Volume] {
        // Une destination ne peut pas être l'unique source.
        model.volumes.filter { sources != [$0.uuid] }
    }
    private var chosen: Volume? { candidates.first { $0.uuid == destination } }
    private var rows: [FileRow] { request.rows.filter { $0.diskUUID != destination } }
    private var bytes: Int64 { rows.reduce(0) { $0 + $1.size } }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(tr("Copier vers un autre disque")).font(.headline)
            Text(tr("%@ fichiers · %@", rows.count, formatSize(bytes)))
            Picker(tr("Destination"), selection: $destination) {
                Text(tr("Choisir…")).tag(String?.none)
                ForEach(candidates) {
                    Text(tr("%@ (%@ libres)", $0.name, formatSize($0.free))).tag(String?.some($0.uuid))
                }
            }
            TextField(tr("Dossier sur la destination (vide : racine)"), text: $folder)
            Toggle(tr("Ignorer les contenus déjà présents sur la destination"), isOn: $skipExisting)
            if candidates.isEmpty {
                Text(tr("Branchez un autre disque.")).foregroundStyle(.orange)
            } else if let chosen, chosen.free < bytes {
                Text(tr("Espace probablement insuffisant sur %@.", chosen.name))
                    .foregroundStyle(.orange)
            }
            Text(tr("L'arborescence est conservée. Aucun fichier existant n'est écrasé."))
                .foregroundStyle(.secondary)
            HStack {
                Spacer()
                Button(tr("Annuler"), role: .cancel) { dismiss() }.keyboardShortcut(.cancelAction)
                Button(tr("Copier")) {
                    if let chosen {
                        model.copy(rows, to: chosen, folder: folder, skipExisting: skipExisting)
                    }
                    dismiss()
                }
                .keyboardShortcut(.defaultAction)
                .disabled(chosen == nil || rows.isEmpty)
            }
        }
        .padding()
        .frame(width: 400)
        .onAppear {
            destination = candidates.first?.uuid
            folder = tr("Copie de ") + (Set(request.rows.map(\.diskName)).sorted().first ?? "")
            if sources.count > 1 { folder = tr("Copies") }
        }
    }
}

struct CopiesView: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Group {
            if model.copies.isEmpty {
                ContentUnavailableView(
                    tr("Aucune copie"), systemImage: "doc.on.doc.fill",
                    description: Text(
                        tr("Sélectionnez des fichiers ou des dossiers dans une liste, puis « Copier vers… ».")))
            } else {
                ScrollView {
                    VStack(spacing: 12) { ForEach(model.copies) { card($0) } }.padding()
                }
            }
        }
        .navigationTitle(tr("Copies"))
    }

    private func card(_ job: CopyJob) -> some View {
        let running = model.runningCopy == job.id
        let progress = running ? model.copyProgress : nil
        let done = progress?.doneBytes ?? job.doneBytes
        return GroupBox {
            VStack(alignment: .leading, spacing: 6) {
                HStack {
                    Text("\(job.sourceName) → \(job.destinationName)\(job.folder.isEmpty ? "" : " / \(job.folder)")")
                        .font(.headline)
                        .lineLimit(1)
                        .truncationMode(.middle)
                    Spacer(minLength: 8)
                    if running || job.status == .waiting {
                        Button(tr("Pause"), systemImage: "pause.fill") { model.pauseCopy(job.id) }
                            .help(tr("Mettre en pause"))
                    } else if job.pending > 0 {
                        Button(tr("Reprendre"), systemImage: "play.fill") { model.resumeCopy(job.id) }
                            .help(tr("Reprendre"))
                    }
                    if job.failed > 0, !running {
                        Button(tr("Réessayer les échecs"), systemImage: "arrow.clockwise") {
                            model.retryCopy(job.id)
                        }
                        .help(tr("Réessayer les échecs"))
                    }
                    if !running {
                        Button(tr("Retirer"), systemImage: "trash") { model.deleteCopy(job) }
                            .help(tr("Retirer de la liste (les fichiers copiés restent)"))
                    }
                }
                .labelStyle(.iconOnly)
                ProgressView(value: Double(min(done, job.totalBytes)),
                             total: Double(max(job.totalBytes, 1)))
                Text(status(job, progress: progress))
                if let progress {
                    Text((progress.verifying ? tr("Vérification : ") : "") + progress.currentPath)
                        .font(.caption)
                        .lineLimit(1)
                        .truncationMode(.middle)
                        .help(progress.currentPath)
                }
                if job.failed > 0 {
                    Button(tr("%@ fichiers non copiés", job.failed)) {
                        model.failureReport = job.id
                    }
                    .foregroundStyle(.orange)
                }
            }
            .padding(6)
        }
    }

    private func status(_ job: CopyJob, progress: CopyProgress?) -> String {
        let files = progress?.doneFiles ?? job.total - job.pending
        var text = tr("%@/%@ fichiers · %@ / %@", files, job.total, formatSize(progress?.doneBytes ?? job.doneBytes), formatSize(job.totalBytes))
        if let progress {
            let speed = Double(progress.writtenBytes)
                / max(Date().timeIntervalSince(model.copyStarted), 1)
            if speed > 1_000_000 {
                let left = Double(max(job.totalBytes - progress.doneBytes, 0)) / speed
                text += tr(
                    " · %@/s · reste %@", formatSize(Int64(speed)),
                    Duration.seconds(left).formatted(.units(allowed: [.hours, .minutes])))
            }
        } else {
            text += " · \(tr(job.status.rawValue))"
        }
        if job.skipped > 0 { text += tr(" · %@ déjà présents", job.skipped) }
        return text
    }
}

/// Liste des fichiers qui n'ont pas pu être copiés.
struct FailureList: View {
    let failures: [CopyFailure]

    var body: some View {
        List(failures) { failure in
            VStack(alignment: .leading) {
                Text("\(failure.source)/\(failure.path)")
                    .textSelection(.enabled)
                    .help("/Volumes/\(failure.source)/\(failure.path)")
                Text(tr("vers %@ : %@", failure.destination, failure.message))
                    .foregroundStyle(.orange)
            }
        }
    }
}

struct FailureSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    let job: Int64
    @State private var failures: [CopyFailure] = []

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(tr("%@ fichiers n'ont pas pu être copiés", failures.count)).font(.headline)
            FailureList(failures: failures)
            HStack {
                Button(tr("Réessayer")) {
                    model.retryCopy(job)
                    dismiss()
                }
                .disabled(failures.isEmpty)
                Spacer()
                Button(tr("Fermer")) { dismiss() }.keyboardShortcut(.defaultAction)
            }
        }
        .padding()
        .frame(minWidth: 420, minHeight: 300)
        .task(id: model.revision) {
            failures = await model.load { [job] in try $0.copyFailures(job: job) } ?? []
        }
    }
}
