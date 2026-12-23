import AppKit
import DiskCore
import Observation
import UniformTypeIdentifiers

@MainActor
@Observable
final class AppModel {
    private(set) var disks: [Disk] = []
    private(set) var volumes: [Volume] = []
    /// Dossiers de ce Mac déjà inventoriés et toujours présents.
    private(set) var folders: [Volume] = []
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
    private(set) var copies: [CopyJob] = []
    private(set) var runningCopy: Int64?
    private(set) var copyProgress: CopyProgress?
    private(set) var copyStarted = Date()
    private var copyTask: Task<Void, Never>?
    var copyRequest: CopyRequest?
    /// Copie dont on affiche les fichiers non copiés.
    var failureReport: Int64?

    private(set) var ejecting: Set<String> = []
    private(set) var unmounted: [UnmountedVolume] = []
    private(set) var mounting: Set<String> = []

    private var watcher: DiskWatcher?
    private var unmountedTask: Task<Void, Never>?

    /// Regroupe les rafales d'événements : seule la dernière demande interroge `diskutil`.
    private func refreshUnmounted() {
        unmountedTask?.cancel()
        unmountedTask = Task {
            try? await Task.sleep(for: .milliseconds(500))
            if Task.isCancelled { return }
            let found = await Task.detached { UnmountedVolume.list() }.value
            if !Task.isCancelled { unmounted = found }
        }
    }

    func mount(_ volume: UnmountedVolume) {
        guard mounting.insert(volume.id).inserted else { return }
        Task {
            do {
                try await Task.detached { try volume.mount() }.value
            } catch {
                errorMessage = tr("Impossible de monter %@ : %@", volume.name, error.localizedDescription)
            }
            mounting.remove(volume.id)
            refresh()
        }
    }

    /// Vrai si un scan ou une copie utilise ce disque.
    func isInUse(_ uuid: String) -> Bool {
        isScanning(uuid) || copies.contains {
            $0.id == runningCopy && ($0.sourceUUID == uuid || $0.destinationUUID == uuid)
        }
    }

    func eject(_ volume: Volume) {
        guard !isInUse(volume.uuid), ejecting.insert(volume.uuid).inserted else { return }
        Task {
            do {
                // Démonte sans éjecter le périphérique, pour pouvoir le remonter.
                try await FileManager.default.unmountVolume(at: volume.root, options: [])
                infoMessage = tr("%@ est démonté : vous pouvez le débrancher.", volume.name)
            } catch {
                errorMessage = tr("Impossible d'éjecter %@ : %@", volume.name, error.localizedDescription)
            }
            ejecting.remove(volume.uuid)
            refresh()
        }
    }

    var isScanning: Bool { !tasks.isEmpty }
    var isBusy: Bool { isScanning || runningCopy != nil }
    func isScanning(_ uuid: String) -> Bool { tasks[uuid] != nil }

    init() {
        // Une copie interrompue par la fermeture de l'app attend une reprise manuelle.
        do {
            let database = try Database()
            for job in try database.copyJobs() where job.status == .waiting {
                try database.setCopyStatus(job.id, .paused)
            }
        } catch {
            errorMessage = error.localizedDescription
        }
        refresh()
        watcher = DiskWatcher { [weak self] in self?.refreshUnmounted() }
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
            let database = try Database()
            disks = try database.disks()
            copies = try database.copyJobs()
            folders = disks.compactMap { disk in
                guard LocalSource.isOnThisMac(disk.uuid),
                      let path = LocalSource.path(of: disk.uuid),
                      FileManager.default.fileExists(atPath: path) else { return nil }
                return LocalSource.volume(for: URL(fileURLWithPath: path), name: disk.name)
            }
        } catch {
            errorMessage = error.localizedDescription
        }
        revision += 1
        startNextCopy()
        refreshUnmounted()
    }

    /// Une seule suppression à la fois : chacune compte sur les exemplaires que l'autre garde.
    private(set) var isDeleting = false

    func trash(_ location: DuplicateLocation, files: Int, size: Int64) {
        guard !isBusy, !isDeleting else { return }
        let alert = NSAlert()
        alert.messageText = tr("Mettre « %@ » à la corbeille ?", (location.path as NSString).lastPathComponent)
        alert.informativeText = tr(
            "%@\n%@ fichiers · %@\n\nL'autre exemplaire est vérifié avant la suppression. La place est libérée quand la corbeille est vidée.",
            "\(location.diskName)/\(location.path)", files, formatSize(size))
        alert.addButton(withTitle: tr("Mettre à la corbeille"))
        alert.addButton(withTitle: tr("Annuler"))
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        isDeleting = true
        let roots = Dictionary(
            (volumes + folders).map { ($0.uuid, $0.root) }, uniquingKeysWith: { first, _ in first })
        Task {
            await load {
                try $0.delete(disk: location.diskUUID, path: location.path, roots: roots) {
                    try FileManager.default.trashItem(at: $0, resultingItemURL: nil)
                }
            }
            isDeleting = false
            refresh()
        }
    }

    func load<T: Sendable>(_ work: @escaping @Sendable (Database) throws -> T) async -> T? {
        do {
            return try await Task.detached { try work(Database()) }.value
        } catch {
            errorMessage = error.localizedDescription
            return nil
        }
    }

    func chooseFolder() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.prompt = tr("Scanner")
        panel.message = tr("Dossier de ce Mac à inventorier")
        panel.directoryURL = FileManager.default.homeDirectoryForCurrentUser
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            try LocalSource.validate(url, existing: disks.map(\.uuid))
        } catch {
            errorMessage = error.localizedDescription
            return
        }
        let machine = Host.current().localizedName ?? "Mac"
        let name = "\(machine) · \(url.lastPathComponent)"
        scan(LocalSource.volume(for: url, name: name), verify: false)
        // Le scan enregistre l'entrée dès son démarrage.
        Task {
            try? await Task.sleep(for: .seconds(1))
            refresh()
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
                options: [.userInitiated, .idleSystemSleepDisabled], reason: tr("Scan de disque"))
            defer { ProcessInfo.processInfo.endActivity(activity) }
            let message: String
            do {
                let report = try await DiskCore.Scanner(database: Database())
                    .scan(
                        volume, verify: verify,
                        currentUUID: { LocalSource.currentUUID(at: $0, expecting: volume.uuid) },
                        progress: update)
                message = tr("Terminé : %@ fichiers, %@ lus, %@ erreurs, %@ corrompus, %@ disparus", report.files, report.hashed, report.errors, report.corrupted, report.removed)
            } catch is CancellationError {
                message = tr("Scan interrompu. Relancer pour reprendre.")
            } catch {
                message = tr("Échec : %@", error.localizedDescription)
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

    // MARK: - Copies

    func copy(_ rows: [FileRow], to destination: Volume, folder: String, skipExisting: Bool) {
        changeCopies { database in
            for files in Dictionary(grouping: rows, by: \.diskUUID).values {
                try database.createCopy(
                    files, to: destination, folder: folder, skipExisting: skipExisting)
            }
        }
    }

    func pauseCopy(_ id: Int64) {
        changeCopies { try $0.setCopyStatus(id, .paused) }
        if runningCopy == id { copyTask?.cancel() }
    }

    func resumeCopy(_ id: Int64) { changeCopies { try $0.setCopyStatus(id, .waiting) } }

    func retryCopy(_ id: Int64) { changeCopies { try $0.retryCopy(id) } }

    func deleteCopy(_ job: CopyJob) { changeCopies { try $0.deleteCopy(job.id) } }

    private func changeCopies(_ change: (Database) throws -> Void) {
        do {
            try change(Database())
        } catch {
            errorMessage = error.localizedDescription
        }
        refresh()
    }

    /// Une seule copie à la fois ; reprend seule quand les disques sont rebranchés.
    private func startNextCopy() {
        guard copyTask == nil else { return }
        func volume(_ uuid: String) -> Volume? { (volumes + folders).first { $0.uuid == uuid } }
        let ready = copies.reversed().compactMap { job -> (CopyJob, Volume, Volume)? in
            guard job.status == .waiting || job.status == .disconnected,
                  let source = volume(job.sourceUUID),
                  let destination = volume(job.destinationUUID) else { return nil }
            return (job, source, destination)
        }.first
        guard let (job, source, destination) = ready else { return }
        runningCopy = job.id
        copyStarted = Date()
        let update: @Sendable (CopyProgress) -> Void = { [weak self] value in
            Task { @MainActor in
                if self?.runningCopy == job.id { self?.copyProgress = value }
            }
        }
        copyTask = Task.detached { [weak self] in
            let activity = ProcessInfo.processInfo.beginActivity(
                options: [.userInitiated, .idleSystemSleepDisabled], reason: tr("Copie de fichiers"))
            defer { ProcessInfo.processInfo.endActivity(activity) }
            var status: CopyJob.Status?
            var message: String?
            do {
                try await Copier(database: Database())
                    .run(
                        job, source: source, destination: destination,
                        currentUUID: { root in
                            LocalSource.currentUUID(
                                at: root,
                                expecting: root == source.root ? source.uuid : destination.uuid)
                        },
                        progress: update)
            } catch is CancellationError {
            } catch let error as CopyDisconnected {
                status = .disconnected
                message = error.localizedDescription + tr(" Elle reprendra au rebranchement.")
            } catch {
                status = .paused
                message = error.localizedDescription
            }
            await self?.finishCopy(job.id, status, message)
        }
    }

    private func finishCopy(_ id: Int64, _ status: CopyJob.Status?, _ message: String?) {
        copyTask = nil
        runningCopy = nil
        copyProgress = nil
        do {
            let database = try Database()
            if let status { try database.setCopyStatus(id, status) }
            let finished = try database.copyJobs().contains { $0.id == id && $0.status == .done }
            if finished, try !database.copyFailures(job: id).isEmpty { failureReport = id }
        } catch {
            errorMessage = error.localizedDescription
        }
        if let message { infoMessage = message }
        refresh()
    }

    /// nil si le disque n'est pas branché.
    func url(disk uuid: String, path: String) -> URL? {
        guard let root = (volumes + folders).first(where: { $0.uuid == uuid })?.root else { return nil }
        return path.isEmpty ? root : root.appendingPathComponent(path)
    }

    func url(for row: FileRow) -> URL? { url(disk: row.diskUUID, path: row.path) }

    /// Montre les fichiers dans le Finder, sélectionnés, sans les ouvrir.
    func reveal(_ urls: [URL]) {
        let found = urls.filter { FileManager.default.fileExists(atPath: $0.path) }
        if let missing = urls.first(where: { !found.contains($0) }) {
            errorMessage = tr("Introuvable : %@. Le fichier a peut-être été déplacé.", missing.path)
        }
        if !found.isEmpty { NSWorkspace.shared.activateFileViewerSelecting(found) }
    }

    private var inventoryType: UTType {
        UTType(filenameExtension: Database.exportExtension) ?? .data
    }

    private var inventoryName: String {
        let machine = Host.current().localizedName ?? "Mac"
        let day = Date().formatted(.iso8601.year().month().day())
        return tr("Inventaire %@ %@.%@", machine, day, Database.exportExtension)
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
                errorMessage = tr("AirDrop n'est pas disponible.")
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
                (tr("Ajoutés"), report.added), (tr("Mis à jour"), report.updated),
                (tr("Conservés tels quels"), report.skipped),
            ]
            let text = lines.filter { !$0.1.isEmpty }
                .map { "\($0.0) : \($0.1.joined(separator: ", "))" }
                .joined(separator: "\n")
            infoMessage = text.isEmpty ? tr("Aucun disque dans ce fichier.") : text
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
                infoMessage = tr("Vous avez la dernière version (%@).", Updater.currentVersion)
            }
        } catch {
            if !silent { errorMessage = error.localizedDescription }
        }
    }

    func installUpdate() {
        guard let update, !isUpdating else { return }
        guard !isBusy else { return }
        // Sans paquet .app à remplacer : téléchargement manuel.
        guard Updater.canInstall else {
            NSWorkspace.shared.open(update.page)
            showUpdate = false
            return
        }
        isUpdating = true
        Task {
            do {
                try await Updater.install(update, team: Updater.teamIdentifier)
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
                    throw Updater.Failure(tr("Le serveur a répondu %@.", status))
                }
                infoMessage = tr("Rapport envoyé. Merci !")
            } catch {
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(report.summary, forType: .string)
                errorMessage = tr("Envoi impossible : %@\nLe rapport est copié dans le presse-papiers.", error.localizedDescription)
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
