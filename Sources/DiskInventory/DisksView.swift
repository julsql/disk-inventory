import DiskCore
import SwiftUI

struct DisksView: View {
    @Environment(AppModel.self) private var model
    @State private var verify = false
    @State private var toForget: Disk?

    private var offline: [Disk] {
        model.disks.filter { disk in
            !(model.volumes + model.folders).contains { $0.uuid == disk.uuid }
        }
    }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 12) {
                Text("Branchés").font(.title2.bold())
                if model.volumes.isEmpty { Text("Aucun disque externe détecté.") }
                ForEach(model.volumes) { volume in
                    card(
                        name: volume.name, capacity: volume.capacity, free: volume.free,
                        disk: model.disks.first { $0.uuid == volume.uuid }, volume: volume)
                }
                ForEach(model.unmounted) { volume in
                    GroupBox {
                        HStack {
                            Label(volume.name, systemImage: "externaldrive.badge.xmark")
                                .font(.headline)
                            Text("Non monté · \(formatSize(volume.size))")
                                .foregroundStyle(.secondary)
                            Spacer()
                            Button("Monter") { model.mount(volume) }
                                .disabled(model.mounting.contains(volume.id))
                        }
                        .padding(6)
                    }
                }
                Text("Sur ce Mac").font(.title2.bold()).padding(.top)
                ForEach(model.folders) { folder in
                    card(
                        name: folder.name, capacity: folder.capacity, free: folder.free,
                        disk: model.disks.first { $0.uuid == folder.uuid }, volume: folder)
                }
                Button("Scanner un dossier de ce Mac…", systemImage: "folder.badge.plus") {
                    model.chooseFolder()
                }
                if !offline.isEmpty {
                    Text("Non branchés (déjà inventoriés)").font(.title2.bold()).padding(.top)
                    ForEach(offline) { disk in
                        card(name: disk.name, capacity: disk.capacity, free: disk.free,
                             disk: disk, volume: nil)
                    }
                }
            }
            .padding()
        }
        .navigationTitle("Disques")
        .toolbar {
            Button("Importer", systemImage: "square.and.arrow.down") { model.chooseInventory() }
                .help("Importer un inventaire")
            Button("Exporter", systemImage: "square.and.arrow.up") { model.exportInventory() }
                .help("Exporter l'inventaire dans un fichier")
                .disabled(model.disks.isEmpty)
            Button("AirDrop", systemImage: "dot.radiowaves.left.and.right") {
                model.airDropInventory()
            }
            .help("Envoyer l'inventaire par AirDrop")
            .disabled(model.disks.isEmpty)
            Toggle("Vérification complète", isOn: $verify)
                .help("Relit tous les fichiers, même inchangés, pour détecter la corruption")
            Button("Tout scanner") {
                model.volumes.forEach { model.scan($0, verify: verify) }
            }
            .disabled(model.volumes.isEmpty)
            Button("Actualiser", systemImage: "arrow.clockwise") { model.refresh() }
                .help("Actualiser la liste des disques")
        }
        .confirmationDialog(
            "Retirer « \(toForget?.name ?? "") » de l'inventaire ?",
            isPresented: Binding(get: { toForget != nil }, set: { if !$0 { toForget = nil } }),
            presenting: toForget
        ) { disk in
            Button("Retirer", role: .destructive) { model.forget(disk) }
            Button("Annuler", role: .cancel) {}
        } message: { _ in
            Text("Les fichiers du disque ne sont pas touchés. Il faudra le rescanner.")
        }
    }

    private func card(
        name: String, capacity: Int64, free: Int64, disk: Disk?, volume: Volume?
    ) -> some View {
        GroupBox {
            VStack(alignment: .leading, spacing: 6) {
                HStack {
                    Label(name, systemImage: "externaldrive.fill").font(.headline)
                    Spacer()
                    if let volume {
                        if model.isScanning(volume.uuid) {
                            Button("Arrêter") { model.cancel(volume.uuid) }
                        } else {
                            Button("Scanner") { model.scan(volume, verify: verify) }
                                .disabled(model.ejecting.contains(volume.uuid))
                        }
                        if LocalSource.path(of: volume.uuid) == nil {
                        Button("Éjecter", systemImage: "eject.fill") { model.eject(volume) }
                            .labelStyle(.iconOnly)
                            .disabled(
                                model.isInUse(volume.uuid) || model.ejecting.contains(volume.uuid))
                            .help(model.isInUse(volume.uuid)
                                ? "Scan ou copie en cours : arrêtez-le avant d'éjecter" : "Éjecter (démonter)")
                        }
                    }
                    if let disk, !model.isScanning(disk.uuid) {
                        Button("Retirer", systemImage: "trash") { toForget = disk }
                            .labelStyle(.iconOnly)
                            .help("Retirer de l'inventaire (les fichiers du disque restent)")
                    }
                }
                if let path = disk.flatMap({ LocalSource.path(of: $0.uuid) }) ?? volume.flatMap({ LocalSource.path(of: $0.uuid) }) {
                    Text(path).font(.caption).foregroundStyle(.secondary).textSelection(.enabled)
                }
                ProgressView(value: Double(max(capacity - free, 0)),
                             total: Double(max(capacity, 1)))
                Text("\(formatSize(free)) libres sur \(formatSize(capacity))")
                if let disk {
                    Text(summary(disk)).foregroundStyle(.secondary)
                } else {
                    Text("Jamais scanné").foregroundStyle(.secondary)
                }
                if let volume, let progress = model.progress[volume.uuid] {
                    ScanView(progress: progress, start: model.startedAt[volume.uuid] ?? Date())
                }
                if let volume, let message = model.messages[volume.uuid] { Text(message) }
            }
            .padding(6)
        }
    }

    private func summary(_ disk: Disk) -> String {
        var parts = ["\(disk.files) fichiers inventoriés (\(formatSize(disk.size)))"]
        if let date = disk.lastScan {
            parts.append("scan \(disk.status) le "
                + date.formatted(date: .abbreviated, time: .shortened))
        }
        if disk.errors > 0 { parts.append("\(disk.errors) illisibles") }
        if disk.corrupted > 0 { parts.append("\(disk.corrupted) corrompus") }
        if disk.unreadableFolders > 0 {
            parts.append("\(disk.unreadableFolders) dossiers inaccessibles")
        }
        return parts.joined(separator: " · ")
    }
}

struct ScanView: View {
    let progress: ScanProgress
    let start: Date

    var body: some View {
        if progress.listing {
            ProgressView("Liste des fichiers…").controlSize(.small)
        } else {
            VStack(alignment: .leading) {
                ProgressView(value: Double(progress.doneBytes),
                             total: Double(max(progress.totalBytes, progress.doneBytes, 1)))
                Text(status)
                Text(progress.currentPath).font(.caption).lineLimit(1).truncationMode(.middle)
            }
        }
    }

    private var status: String {
        var text = "\(progress.doneFiles)/\(progress.totalFiles) fichiers · "
            + "\(formatSize(progress.doneBytes)) / \(formatSize(progress.totalBytes))"
        let speed = Double(progress.readBytes) / max(Date().timeIntervalSince(start), 1)
        if speed > 1_000_000 {
            let remaining = Double(max(progress.totalBytes - progress.doneBytes, 0)) / speed
            text += " · \(formatSize(Int64(speed)))/s · reste "
                + Duration.seconds(remaining).formatted(.units(allowed: [.hours, .minutes]))
        }
        return text
    }
}
