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
            Text("Copier vers un autre disque").font(.headline)
            Text("\(rows.count) fichiers · \(formatSize(bytes))")
            Picker("Destination", selection: $destination) {
                Text("Choisir…").tag(String?.none)
                ForEach(candidates) {
                    Text("\($0.name) (\(formatSize($0.free)) libres)").tag(String?.some($0.uuid))
                }
            }
            TextField("Dossier sur la destination (vide : racine)", text: $folder)
            Toggle("Ignorer les contenus déjà présents sur la destination", isOn: $skipExisting)
            if candidates.isEmpty {
                Text("Branchez un autre disque.").foregroundStyle(.orange)
            } else if let chosen, chosen.free < bytes {
                Text("Espace probablement insuffisant sur \(chosen.name).")
                    .foregroundStyle(.orange)
            }
            Text("L'arborescence est conservée. Aucun fichier existant n'est écrasé.")
                .foregroundStyle(.secondary)
            HStack {
                Spacer()
                Button("Annuler", role: .cancel) { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Copier") {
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
            folder = "Copie de " + (Set(request.rows.map(\.diskName)).sorted().first ?? "")
            if sources.count > 1 { folder = "Copies" }
        }
    }
}

struct CopiesView: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Group {
            if model.copies.isEmpty {
                ContentUnavailableView(
                    "Aucune copie", systemImage: "doc.on.doc.fill",
                    description: Text(
                        "Sélectionnez des fichiers ou des dossiers dans une liste, puis « Copier vers… »."))
            } else {
                ScrollView {
                    VStack(spacing: 12) { ForEach(model.copies) { card($0) } }.padding()
                }
            }
        }
        .navigationTitle("Copies")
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
                        Button("Pause", systemImage: "pause.fill") { model.pauseCopy(job.id) }
                            .help("Mettre en pause")
                    } else if job.pending > 0 {
                        Button("Reprendre", systemImage: "play.fill") { model.resumeCopy(job.id) }
                            .help("Reprendre")
                    }
                    if job.failed > 0, !running {
                        Button("Réessayer les échecs", systemImage: "arrow.clockwise") {
                            model.retryCopy(job.id)
                        }
                        .help("Réessayer les échecs")
                    }
                    if !running {
                        Button("Retirer", systemImage: "trash") { model.deleteCopy(job) }
                            .help("Retirer de la liste (les fichiers copiés restent)")
                    }
                }
                .labelStyle(.iconOnly)
                ProgressView(value: Double(min(done, job.totalBytes)),
                             total: Double(max(job.totalBytes, 1)))
                Text(status(job, progress: progress))
                if let progress {
                    Text((progress.verifying ? "Vérification : " : "") + progress.currentPath)
                        .font(.caption)
                        .lineLimit(1)
                        .truncationMode(.middle)
                        .help(progress.currentPath)
                }
                if job.failed > 0 {
                    Button("\(job.failed) fichiers non copiés") {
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
        var text = "\(files)/\(job.total) fichiers · "
            + "\(formatSize(progress?.doneBytes ?? job.doneBytes)) / \(formatSize(job.totalBytes))"
        if let progress {
            let speed = Double(progress.writtenBytes)
                / max(Date().timeIntervalSince(model.copyStarted), 1)
            if speed > 1_000_000 {
                let left = Double(max(job.totalBytes - progress.doneBytes, 0)) / speed
                text += " · \(formatSize(Int64(speed)))/s · reste "
                    + Duration.seconds(left).formatted(.units(allowed: [.hours, .minutes]))
            }
        } else {
            text += " · \(job.status.rawValue)"
        }
        if job.skipped > 0 { text += " · \(job.skipped) déjà présents" }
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
                Text("vers \(failure.destination) : \(failure.message)")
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
            Text("\(failures.count) fichiers n'ont pas pu être copiés").font(.headline)
            FailureList(failures: failures)
            HStack {
                Button("Réessayer") {
                    model.retryCopy(job)
                    dismiss()
                }
                .disabled(failures.isEmpty)
                Spacer()
                Button("Fermer") { dismiss() }.keyboardShortcut(.defaultAction)
            }
        }
        .padding()
        .frame(minWidth: 420, minHeight: 300)
        .task(id: model.revision) {
            failures = await model.load { [job] in try $0.copyFailures(job: job) } ?? []
        }
    }
}
