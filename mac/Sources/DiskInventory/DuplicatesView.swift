import AppKit
import DiskCore
import SwiftUI

struct DuplicatesView: View {
    private enum Tab: CaseIterable {
        case folders, covered, files, list
    }

    private struct Trigger: Hashable {
        let sameDisk: Bool
        let revision: Int
    }

    @Environment(AppModel.self) private var model
    @State private var tab = Tab.folders
    @State private var disk: Int64?
    @State private var sameDisk = true
    @State private var text = ""
    @State private var report = DuplicateReport()
    @State private var loading = true
    @State private var shown = Self.page
    private static let page = 200

    private func groups(_ tab: Tab) -> [DuplicateGroup] {
        switch tab {
        case .folders: report.folders
        case .covered: report.covered
        case .files: report.files
        case .list: []
        }
    }

    private var visible: [DuplicateGroup] {
        let uuid = model.disks.first { $0.id == disk }?.uuid
        return groups(tab).filter { group in
            (uuid == nil || group.locations.contains { $0.diskUUID == uuid })
                && (text.isEmpty
                    || group.locations.contains { $0.path.localizedStandardContains(text) })
        }
    }

    private func title(_ tab: Tab) -> String {
        switch tab {
        case .folders: tr("Dossiers identiques (%@)", report.folders.count)
        case .covered: tr("Dossiers copiés ailleurs (%@)", report.covered.count)
        case .files: tr("Fichiers (%@)", report.files.count)
        case .list: tr("Liste détaillée")
        }
    }

    private var hint: String {
        switch tab {
        case .folders: tr("Ces dossiers ont exactement le même contenu : un seul exemplaire suffit.")
        case .covered:
            tr("Chaque fichier de ces dossiers existe aussi ailleurs, réparti dans les dossiers listés.")
        case .files: tr("Fichiers en double qui ne font pas partie d'un dossier identique.")
        case .list: ""
        }
    }

    private var tabs: some View {
        Picker("", selection: $tab) {
            ForEach(Tab.allCases, id: \.self) { Text(title($0)).tag($0) }
        }
        .labelsHidden()
    }

    var body: some View {
        VStack(spacing: 0) {
            VStack(alignment: .leading) {
                ViewThatFits(in: .horizontal) {
                    tabs.pickerStyle(.segmented).fixedSize()
                    tabs.pickerStyle(.menu)
                }
                HStack {
                    DiskPicker(title: tr("Disque"), selection: $disk)
                    if tab != .list {
                        Toggle(tr("Compter les copies entre disques"), isOn: Binding(
                            get: { !sameDisk }, set: { sameDisk = !$0 }))
                        TextField(tr("Filtrer par nom ou dossier"), text: $text)
                            .textFieldStyle(.roundedBorder)
                    }
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(8)
            if tab == .list {
                Report(key: disk, noteTitle: tr("Sur ce disque")) {
                    [disk] in try $0.duplicates(disk: disk)
                }
            } else {
                results
            }
        }
        .task(id: Trigger(sameDisk: sameDisk, revision: model.revision)) {
            loading = true
            let result = await model.load { [sameDisk] in
                Duplicates.find(try $0.allFiles(), sameDisk: sameDisk)
            }
            if !Task.isCancelled {
                report = result ?? DuplicateReport()
                loading = false
            }
        }
        .onChange(of: [tab.hashValue, Int(disk ?? -1), text.hashValue]) { shown = Self.page }
        .navigationTitle(tr("Doublons"))
    }

    @ViewBuilder private var results: some View {
        let groups = visible
        HStack {
            if loading { ProgressView().controlSize(.small) }
            VStack(alignment: .leading) {
                if tab != .covered {
                    Text(tr("%@ récupérables", formatSize(groups.reduce(0) { $0 + $1.reclaimable })))
                        .font(.headline)
                }
                Text(hint).foregroundStyle(.secondary)
            }
            Spacer()
        }
        .padding([.horizontal, .bottom], 8)
        if groups.isEmpty, !loading {
            ContentUnavailableView(tr("Aucun doublon"), systemImage: "checkmark.circle")
        } else {
            List {
                ForEach(groups.prefix(shown)) { GroupSection(group: $0) }
                if groups.count > shown {
                    Button(tr("Afficher plus (%@ restants)", groups.count - shown)) {
                        shown += Self.page
                    }
                }
            }
        }
    }
}

private struct GroupSection: View {
    @Environment(AppModel.self) private var model
    let group: DuplicateGroup
    @State private var expanded = false
    private static let limit = 6

    private var summary: String {
        switch group.kind {
        case .folders:
            tr("%@ exemplaires · %@ fichiers · %@ chacun",
               group.locations.count, group.files, formatSize(group.size))
        case .covered: tr("%@ fichiers · %@", group.files, formatSize(group.size))
        case .files:
            tr("%@ exemplaires · %@ chacun", group.locations.count, formatSize(group.size))
        }
    }

    private struct Item: Identifiable {
        let id: String
        let index: Int
        let location: DuplicateLocation
    }

    private var rows: [Item] {
        let locations = expanded ? group.locations : Array(group.locations.prefix(Self.limit))
        return locations.enumerated().map {
            Item(id: "\(group.id)|\($1.diskUUID)|\($1.path)", index: $0, location: $1)
        }
    }

    var body: some View {
        SwiftUI.Section {
            // Identifiants propres au groupe : sinon la liste mélange les lignes des sections.
            ForEach(rows) { item in row(item.index, item.location) }
            if group.locations.count > Self.limit, !expanded {
                Button(tr("Voir %@ autres emplacements", group.locations.count - Self.limit)) {
                    expanded = true
                }
                .buttonStyle(.link)
            }
        } header: {
            HStack {
                Label(group.name, systemImage: group.kind == .files
                    ? DiskCore.Category.of(group.name).icon : "folder.fill")
                    .font(.headline)
                Text(summary).foregroundStyle(.secondary)
                Spacer()
                if group.kind != .covered {
                    Text(tr("%@ récupérables", formatSize(group.reclaimable)))
                        .foregroundStyle(.orange)
                }
            }
        }
    }

    private func row(_ index: Int, _ location: DuplicateLocation) -> some View {
        let url = model.url(disk: location.diskUUID, path: location.path)
        let parts = location.path.split(separator: "/")
        let parent = parts.dropLast().joined(separator: " ▸ ")
        let full = location.path.isEmpty
            ? location.diskName : "\(location.diskName)/\(location.path)"
        return HStack(alignment: .firstTextBaseline) {
            Text(location.diskName)
                .padding(.horizontal, 6)
                .background(.quaternary, in: RoundedRectangle(cornerRadius: 4))
            (Text(parent.isEmpty ? "" : parent + " ▸ ").foregroundStyle(.secondary)
                + Text(parts.last.map(String.init) ?? tr("racine du disque")).bold())
                .help(full)
                .textSelection(.enabled)
            Spacer()
            if group.kind == .covered {
                Text(index == 0
                    ? tr("ce dossier") : tr("contient %@ de ces fichiers", location.matched))
                    .foregroundStyle(index == 0 ? Color.primary : Color.secondary)
            }
            Button(tr("Afficher dans le Finder"), systemImage: "folder") {
                if let url { model.reveal([url]) }
            }
            .disabled(url == nil)
            .help(url == nil ? tr("Disque non branché") : tr("Afficher dans le Finder"))
            Button(tr("Copier le chemin"), systemImage: "doc.on.clipboard") {
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(url?.path ?? full, forType: .string)
            }
            .help(tr("Copier le chemin"))
            // Un dossier « copié ailleurs » : seul lui est redondant, pas ceux qui ont les copies.
            if group.kind != .covered || index == 0 {
                Button(tr("Mettre à la corbeille"), systemImage: "trash") {
                    model.trash(
                        location, files: group.kind == .files ? 1 : group.files, size: group.size)
                }
                .disabled(url == nil || location.path.isEmpty || model.isBusy || model.isDeleting)
                .help(url == nil ? tr("Disque non branché") : tr("Mettre à la corbeille"))
            } else {
                Image(systemName: "trash").hidden()
            }
        }
        .buttonStyle(.borderless)
        .labelStyle(.iconOnly)
    }
}
