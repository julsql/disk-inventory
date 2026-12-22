import AppKit
import DiskCore
import Observation
import UniformTypeIdentifiers

@MainActor
@Observable
final class AppModel {
    private(set) var disks: [Disk] = []
    private(set) var volumes: [Volume] = []
    private(set) var progress: [String: ScanProgress] = [:]
    private(set) var startedAt: [String: Date] = [:]
    private(set) var messages: [String: String] = [:]
    /// Incrémenté quand les données changent, pour recharger les rapports.
    private(set) var revision = 0
    var errorMessage: String?
    var infoMessage: String?
    private(set) var update: Release?
    private(set) var isUpdating = false
    var showUpdate = false
    var crash: CrashReport?
    private var tasks: [String: Task<Void, Never>] = [:]

    var isScanning: Bool { !tasks.isEmpty }
    func isScanning(_ uuid: String) -> Bool { tasks[uuid] != nil }

    init() {
        refresh()
        let center = NSWorkspace.shared.notificationCenter
        for name in [NSWorkspace.didMountNotification, NSWorkspace.didUnmountNotification] {
            center.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.refresh() }
            }
        }
    }

    func refresh() {
        volumes = Volume.mounted()
        do {
            disks = try Database().disks()
        } catch {
            errorMessage = error.localizedDescription
        }
        revision += 1
    }

    func load<T: Sendable>(_ work: @escaping @Sendable (Database) throws -> T) async -> T? {
        do {
            return try await Task.detached { try work(Database()) }.value
        } catch {
            errorMessage = error.localizedDescription
            return nil
        }
    }

    func scan(_ volume: Volume, verify: Bool) {
        let id = volume.uuid
        guard tasks[id] == nil else { return }
        progress[id] = ScanProgress()
        startedAt[id] = Date()
        messages[id] = nil
        let update: @Sendable (ScanProgress) -> Void = { [weak self] value in
            Task { @MainActor in
                if self?.tasks[id] != nil { self?.progress[id] = value }
            }
        }
        tasks[id] = Task.detached { [weak self] in
            // Empêche la mise en veille pendant le scan.
            let activity = ProcessInfo.processInfo.beginActivity(
                options: [.userInitiated, .idleSystemSleepDisabled], reason: "Scan de disque")
            defer { ProcessInfo.processInfo.endActivity(activity) }
            let message: String
            do {
                let report = try await DiskCore.Scanner(database: Database())
                    .scan(volume, verify: verify, progress: update)
                message = "Terminé : \(report.files) fichiers, \(report.hashed) lus, "
                    + "\(report.errors) erreurs, \(report.corrupted) corrompus, "
                    + "\(report.removed) disparus"
            } catch is CancellationError {
                message = "Scan interrompu. Relancer pour reprendre."
            } catch {
                message = "Échec : \(error.localizedDescription)"
            }
            await self?.finish(id, message)
        }
    }

    private func finish(_ id: String, _ message: String) {
        tasks[id] = nil
        progress[id] = nil
        messages[id] = message
        refresh()
    }

    func cancel(_ uuid: String) { tasks[uuid]?.cancel() }

    func forget(_ disk: Disk) {
        do {
            try Database().forget(disk: disk.id)
        } catch {
            errorMessage = error.localizedDescription
        }
        refresh()
    }

    func url(for row: FileRow) -> URL? {
        volumes.first { $0.uuid == row.diskUUID }?.root.appendingPathComponent(row.path)
    }

    private var inventoryType: UTType {
        UTType(filenameExtension: Database.exportExtension) ?? .data
    }

    private var inventoryName: String {
        let machine = Host.current().localizedName ?? "Mac"
        let day = Date().formatted(.iso8601.year().month().day())
        return "Inventaire \(machine) \(day).\(Database.exportExtension)"
    }

    func exportInventory() {
        let panel = NSSavePanel()
        panel.nameFieldStringValue = inventoryName
        panel.allowedContentTypes = [inventoryType]
        guard panel.runModal() == .OK, let url = panel.url else { return }
        Task { await load { try $0.export(to: url) } }
    }

    func airDropInventory() {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(inventoryName)
        Task {
            guard await load({ try $0.export(to: url) }) != nil else { return }
            guard let service = NSSharingService(named: .sendViaAirDrop),
                  service.canPerform(withItems: [url]) else {
                errorMessage = "AirDrop n'est pas disponible."
                return
            }
            service.perform(withItems: [url])
        }
    }

    func chooseInventory() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [inventoryType]
        if panel.runModal() == .OK, let url = panel.url { importInventory(url) }
    }

    func importInventory(_ url: URL) {
        let busy = Set(tasks.keys)
        Task {
            guard let report = await load({ try $0.importInventory(from: url, busy: busy) })
            else { return }
            let lines = [
                ("Ajoutés", report.added), ("Mis à jour", report.updated),
                ("Conservés tels quels", report.skipped),
            ]
            let text = lines.filter { !$0.1.isEmpty }
                .map { "\($0.0) : \($0.1.joined(separator: ", "))" }
                .joined(separator: "\n")
            infoMessage = text.isEmpty ? "Aucun disque dans ce fichier." : text
            refresh()
        }
    }

    /// - Parameter silent: au lancement, ne rien dire s'il n'y a rien de neuf.
    func checkForUpdate(silent: Bool) async {
        do {
            let release = try await Updater.fetchLatest()
            if let release, Release.isNewer(release.version, than: Updater.currentVersion) {
                update = release
                showUpdate = true
            } else if !silent {
                infoMessage = "Vous avez la dernière version (\(Updater.currentVersion))."
            }
        } catch {
            if !silent { errorMessage = error.localizedDescription }
        }
    }

    func installUpdate() {
        guard let update, !isUpdating else { return }
        guard !isScanning else { return }
        // Un build local ne peut pas vérifier la signature : téléchargement manuel.
        guard let team = Updater.teamIdentifier else {
            NSWorkspace.shared.open(update.page)
            showUpdate = false
            return
        }
        isUpdating = true
        Task {
            do {
                try await Updater.install(update, team: team)
            } catch {
                showUpdate = false
                errorMessage = error.localizedDescription
            }
            isUpdating = false
        }
    }

    /// Envoie le rapport au collecteur, qui déclenche l'alerte mail de Grafana.
    func send(_ report: CrashReport, comment: String) {
        crash = nil
        let payload = report.payload(comment: comment)
        Task {
            do {
                var request = URLRequest(url: CrashReport.endpoint)
                request.httpMethod = "POST"
                request.setValue("application/json", forHTTPHeaderField: "Content-Type")
                request.httpBody = try JSONSerialization.data(withJSONObject: payload)
                let (_, response) = try await URLSession.shared.data(for: request)
                let status = (response as? HTTPURLResponse)?.statusCode ?? 0
                guard status == 204 else {
                    throw Updater.Failure("Le serveur a répondu \(status).")
                }
                infoMessage = "Rapport envoyé. Merci !"
            } catch {
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(report.summary, forType: .string)
                errorMessage = "Envoi impossible : \(error.localizedDescription)\n"
                    + "Le rapport est copié dans le presse-papiers."
            }
        }
    }

    func export(_ rows: [FileRow]) {
        let panel = NSSavePanel()
        panel.nameFieldStringValue = "inventaire.csv"
        panel.allowedContentTypes = [.commaSeparatedText]
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            try Summary.csv(rows).write(to: url, atomically: true, encoding: .utf8)
        } catch {
            errorMessage = error.localizedDescription
        }
    }
}

func formatSize(_ bytes: Int64) -> String {
    ByteCountFormatter.string(fromByteCount: bytes, countStyle: .file)
}
