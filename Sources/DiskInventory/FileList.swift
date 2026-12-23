import AppKit
import DiskCore
import SwiftUI

/// Liste de résultats commune à tous les rapports : liste triable ou arborescence.
struct FileList: View {
    @Environment(AppModel.self) private var model
    let rows: [FileRow]
    let loading: Bool
    var noteTitle = tr("Info")

    @State private var asTree = true
    @State private var type = TypeFilter()
    @State private var filtered: [FileRow] = []
    @State private var formats: [(name: String, count: Int)] = []
    @State private var selection = Set<FileRow.ID>()
    @State private var treeSelection = Set<Node.ID>()
    @State private var sortOrder: [KeyPathComparator<FileRow>] = []
    @State private var shown: [FileRow] = []
    @State private var tree: [Node] = []
    @State private var width: CGFloat = 1200
    @State private var columns = TableColumnCustomization<FileRow>()
    @State private var treeColumns = TableColumnCustomization<VisibleNode>()
    @State private var expanded = Set<Node.ID>()
    private static let limit = 5000

    var body: some View {
        VStack(spacing: 0) {
            ViewThatFits(in: .horizontal) {
                HStack {
                    summary.fixedSize()
                    Spacer(minLength: 8)
                    actions
                }
                VStack(alignment: .leading) {
                    summary
                    actions
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .lineLimit(1)
            .padding(8)
            ViewThatFits(in: .horizontal) {
                HStack {
                    categoryPicker.fixedSize()
                    formatPicker.fixedSize()
                    Spacer(minLength: 0)
                }
                HStack {
                    categoryPicker.labelsHidden()
                    formatPicker.labelsHidden()
                }
            }
            .padding([.horizontal, .bottom], 8)
            if asTree { folders } else { files }
            PathBar(targets: selectedTargets) {
                request(
                    asTree
                        ? Tree.rows(under: Tree.selected(treeSelection, in: tree), in: filtered)
                        : shown.filter { selection.contains($0.id) })
            }
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
        .onChange(of: width, initial: true) { adapt() }
        .onChange(of: rows, initial: true) { update() }
        .onChange(of: type.category) { type.format = nil }
        .onChange(of: type) { update() }
        .onChange(of: sortOrder) { update() }
        .onChange(of: asTree) { update() }
    }

    private func request(_ rows: [FileRow]) {
        if !rows.isEmpty { model.copyRequest = CopyRequest(rows: rows) }
    }

    private var summary: some View {
        HStack {
            if loading { ProgressView().controlSize(.small) }
            Text(tr("%@ fichiers · %@", filtered.count, formatSize(filtered.reduce(0) { $0 + $1.size })))
            if !asTree, filtered.count > Self.limit {
                Text(tr("(%@ affichés)", Self.limit))
                    .foregroundStyle(.secondary)
                    .help(tr("Tout est dans le CSV"))
            }
        }
    }

    private var actions: some View {
        HStack {
            Picker("", selection: $asTree) {
                Text(tr("Liste")).tag(false)
                Text(tr("Dossiers")).tag(true)
            }
            .labelsHidden()
            .pickerStyle(.segmented)
            .fixedSize()
            Button(tr("Exporter en CSV"), systemImage: "tablecells") { model.export(filtered) }
                .labelStyle(.iconOnly)
                .help(tr("Exporter en CSV"))
                .disabled(filtered.isEmpty)
        }
    }

    private var categoryPicker: some View {
        Picker("Type", selection: $type.category) {
            ForEach(Category.allCases, id: \.self) {
                Label(tr($0.rawValue), systemImage: $0.icon).tag($0)
            }
        }
    }

    private var formatPicker: some View {
        Picker("Format", selection: $type.format) {
            Text(tr("Tous les formats")).tag(String?.none)
            ForEach(formats, id: \.name) {
                Text("\($0.name.isEmpty ? tr("sans extension") : $0.name) (\($0.count))")
                    .tag(String?.some($0.name))
            }
        }
    }

    /// Masque les colonnes secondaires quand la fenêtre est étroite. Le chemin reste
    /// accessible par l'infobulle et la barre du bas.
    private func adapt() {
        for (id, minimum) in [
            ("disk", 500), ("path", 620), ("copies", 760), ("note", 900), ("media", 1100),
        ] as [(String, CGFloat)] {
            columns[visibility: id] = width < minimum ? .hidden : .visible
        }
        treeColumns[visibility: "size"] = width < 480 ? .hidden : .visible
        treeColumns[visibility: "files"] = width < 600 ? .hidden : .visible
    }

    private func update() {
        filtered = type.apply(rows)
        formats = type.formats(in: rows)
        // Garde le format choisi dans le menu même s'il n'a plus de fichier.
        if let format = type.format, !formats.contains(where: { $0.name == format }) {
            formats.append((name: format, count: 0))
        }
        if asTree {
            tree = Tree.build(filtered)
        } else {
            let sorted = sortOrder.isEmpty ? filtered : filtered.sorted(using: sortOrder)
            shown = Array(sorted.prefix(Self.limit))
        }
    }

    private var folders: some View {
        // Arborescence aplatie à la main : celle de `Table` ne se déplie pas en profondeur.
        Table(
            Tree.visible(tree, expanded: expanded), selection: $treeSelection,
            columnCustomization: $treeColumns
        ) {
            TableColumn("") { row in
                OpenButton(url: model.url(disk: row.node.diskUUID, path: row.node.relativePath))
            }
            .width(24)
            TableColumn(tr("Nom")) { row in
                nameCell(row)
            }
            .width(min: 130, ideal: 350)
            TableColumn(tr("Copies")) { row in
                Text(row.node.status)
                    .foregroundStyle(row.node.alone > 0 ? Color.orange : Color.primary)
            }
            .width(min: 100, ideal: 220)
            TableColumn(tr("Fichiers")) { Text("\($0.node.files)") }.width(60).customizationID("files")
            TableColumn(tr("Taille")) { Text(formatSize($0.node.size)) }
                .width(80)
                .customizationID("size")
        }
        .contextMenu(forSelectionType: Node.ID.self) { ids in
            Button(tr("Afficher dans le Finder")) { model.reveal(urls(Tree.selected(ids, in: tree))) }
                .disabled(urls(Tree.selected(ids, in: tree)).isEmpty)
            Button(tr("Copier le chemin complet")) {
                copy(Tree.selected(ids, in: tree).map(\.path))
            }
            Button(tr("Copier vers un autre disque…")) {
                request(Tree.rows(under: Tree.selected(ids, in: tree), in: filtered))
            }
        } primaryAction: { ids in
            // Double-clic : déplie un dossier, montre un fichier dans le Finder.
            let nodes = Tree.selected(ids, in: tree)
            nodes.filter { $0.children != nil }.forEach { toggle($0.id) }
            let files = urls(nodes.filter { $0.children == nil })
            if !files.isEmpty { model.reveal(files) }
        }
    }

    private func nameCell(_ row: VisibleNode) -> some View {
        let node = row.node
        let open = expanded.contains(node.id)
        return HStack(spacing: 4) {
            Button {
                toggle(node.id)
            } label: {
                Image(systemName: open ? "chevron.down" : "chevron.right").frame(width: 12)
            }
            .buttonStyle(.borderless)
            .help(open ? tr("Replier") : tr("Déplier"))
            .opacity(node.children == nil ? 0 : 1)
            .disabled(node.children == nil)
            Label(
                node.name,
                systemImage: node.fileID == nil ? "folder" : Category.of(node.name).icon)
                .fullPathHelp(node.path)
        }
        .padding(.leading, CGFloat(row.depth) * 16)
    }

    private func toggle(_ id: Node.ID) {
        if expanded.remove(id) == nil { expanded.insert(id) }
    }

    private var files: some View {
        Table(
            shown, selection: $selection, sortOrder: $sortOrder, columnCustomization: $columns
        ) {
            TableColumn("") { OpenButton(url: model.url(for: $0)) }.width(24)
            TableColumn(tr("Nom"), value: \.name) {
                Label($0.name, systemImage: Category.of($0.name).icon).fullPathHelp($0.fullPath)
            }
            .width(min: 100, ideal: 180)
            TableColumn(tr("Disque"), value: \.diskName)
                .width(min: 60, ideal: 110)
                .customizationID("disk")
            TableColumn(tr("Chemin"), value: \.path) {
                Text($0.path).truncationMode(.middle).fullPathHelp($0.fullPath)
            }
            .width(min: 100, ideal: 400, max: 3000)
            .customizationID("path")
            TableColumn(tr("Taille"), value: \.size) { Text(formatSize($0.size)) }.width(80)
            TableColumn(tr("Copies"), value: \.copies) { row in
                Text(row.copies == 0 ? "—" : "\(row.copies)")
            }
            .width(55)
            .customizationID("copies")
            TableColumn(tr("Disques"), value: \.diskCount) { row in
                Text("\(row.diskCount)")
                    .foregroundStyle(row.diskCount == 1 ? Color.orange : Color.primary)
            }
            .width(55)
            TableColumn(noteTitle, value: \.note) { Text($0.note).help($0.note) }
                .customizationID("note")
            TableColumn(tr("Média"), value: \.media) { Text($0.media).help($0.media) }
                .customizationID("media")
        }
        .contextMenu(forSelectionType: FileRow.ID.self) { ids in
            Button(tr("Afficher dans le Finder")) { model.reveal(urls(ids)) }
                .disabled(urls(ids).isEmpty)
            Button(tr("Copier vers un autre disque…")) {
                request(filtered.filter { ids.contains($0.id) })
            }
            Button(tr("Copier le chemin complet")) {
                copy(rows.filter { ids.contains($0.id) }.map(\.fullPath))
            }
            Button(tr("Copier le hash")) {
                copy(rows.filter { ids.contains($0.id) }.map(\.hash))
            }
        } primaryAction: { model.reveal(urls($0)) }
    }

    private var selectedTargets: [Target] {
        asTree
            ? Tree.selected(treeSelection, in: tree).map {
                Target(path: $0.path, url: model.url(disk: $0.diskUUID, path: $0.relativePath))
            }
            : shown.filter { selection.contains($0.id) }.map {
                Target(path: $0.fullPath, url: model.url(for: $0))
            }
    }

    private func urls(_ ids: Set<FileRow.ID>) -> [URL] {
        rows.filter { ids.contains($0.id) }.compactMap(model.url(for:))
    }

    private func urls(_ nodes: [Node]) -> [URL] {
        nodes.compactMap { model.url(disk: $0.diskUUID, path: $0.relativePath) }
    }

}

private struct Target {
    let path: String
    let url: URL?
}

private struct OpenButton: View {
    @Environment(AppModel.self) private var model
    let url: URL?

    var body: some View {
        Button {
            if let url { model.reveal([url]) }
        } label: {
            Image(systemName: "folder")
        }
        .buttonStyle(.borderless)
        .disabled(url == nil)
        .help(url == nil ? tr("Disque non branché") : tr("Afficher dans le Finder"))
    }
}

/// Chemin complet de la sélection, sur autant de lignes que nécessaire.
private struct PathBar: View {
    @Environment(AppModel.self) private var model
    let targets: [Target]
    let onCopy: () -> Void

    var body: some View {
        if !targets.isEmpty {
            let paths = targets.map(\.path)
            let urls = targets.compactMap(\.url)
            Divider()
            HStack(alignment: .top) {
                ScrollView {
                    Text(paths.joined(separator: "\n"))
                        .textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                .frame(maxHeight: 90)
                .fixedSize(horizontal: false, vertical: true)
                Button(tr("Copier vers…"), action: onCopy).fixedSize()
                Group {
                    Button(tr("Afficher dans le Finder"), systemImage: "folder") { model.reveal(urls) }
                        .help(tr("Afficher dans le Finder"))
                        .disabled(urls.isEmpty)
                    Button(tr("Copier le chemin"), systemImage: "doc.on.clipboard") { copy(paths) }
                        .help(tr("Copier le chemin"))
                }
                .labelStyle(.iconOnly)
            }
            .padding(8)
        }
    }
}

private func copy(_ lines: [String]) {
    NSPasteboard.general.clearContents()
    NSPasteboard.general.setString(lines.joined(separator: "\n"), forType: .string)
}

extension View {
    /// Infobulle active sur toute la largeur de la cellule.
    fileprivate func fullPathHelp(_ path: String) -> some View {
        frame(maxWidth: .infinity, alignment: .leading)
            .contentShape(Rectangle())
            .help(path)
    }
}

extension DiskCore.Category {
    var icon: String {
        switch self {
        case .all: "square.grid.2x2"
        case .photos: "photo"
        case .videos: "film"
        case .audio: "music.note"
        case .documents: "doc.text"
        case .other: "doc"
        }
    }
}
