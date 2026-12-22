import AppKit
import DiskCore
import SwiftUI

/// Liste de résultats commune à tous les rapports : liste triable ou arborescence.
struct FileList: View {
    @Environment(AppModel.self) private var model
    let rows: [FileRow]
    let loading: Bool
    var noteTitle = "Info"

    @State private var asTree = false
    @State private var selection = Set<FileRow.ID>()
    @State private var treeSelection = Set<Node.ID>()
    @State private var sortOrder: [KeyPathComparator<FileRow>] = []
    @State private var shown: [FileRow] = []
    @State private var tree: [Node] = []
    private static let limit = 5000

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                if loading { ProgressView().controlSize(.small) }
                Text("\(rows.count) fichiers · \(formatSize(rows.reduce(0) { $0 + $1.size }))")
                if !asTree, rows.count > Self.limit {
                    Text("(\(Self.limit) affichés, tout est dans le CSV)")
                        .foregroundStyle(.secondary)
                }
                Spacer(minLength: 0)
                Picker("", selection: $asTree) {
                    Text("Liste").tag(false)
                    Text("Dossiers").tag(true)
                }
                .pickerStyle(.segmented)
                .fixedSize()
                Button("Exporter en CSV") { model.export(rows) }.disabled(rows.isEmpty)
            }
            .lineLimit(1)
            .padding(8)
            if asTree { folders } else { files }
        }
        .onChange(of: rows, initial: true) { update() }
        .onChange(of: sortOrder) { update() }
        .onChange(of: asTree) { update() }
    }

    private func update() {
        if asTree {
            tree = Tree.build(rows)
        } else {
            let sorted = sortOrder.isEmpty ? rows : rows.sorted(using: sortOrder)
            shown = Array(sorted.prefix(Self.limit))
        }
    }

    private var folders: some View {
        Table(tree, children: \.children, selection: $treeSelection) {
            TableColumn("Nom") { node in
                Label(node.name, systemImage: node.fileID == nil ? "folder" : "doc")
            }
            .width(min: 200, ideal: 350)
            TableColumn("Copies") { node in
                Text(node.status).foregroundStyle(node.alone > 0 ? Color.orange : Color.primary)
            }
            .width(min: 150, ideal: 220)
            TableColumn("Fichiers") { Text("\($0.files)") }.width(70)
            TableColumn("Taille") { Text(formatSize($0.size)) }.width(90)
        }
    }

    private var files: some View {
        Table(shown, selection: $selection, sortOrder: $sortOrder) {
            TableColumn("Nom", value: \.name).width(min: 120, ideal: 180)
            TableColumn("Disque", value: \.diskName).width(min: 80, ideal: 110)
            TableColumn("Chemin", value: \.path) {
                Text($0.path).help($0.path).truncationMode(.middle)
            }
            .width(min: 150, ideal: 260)
            TableColumn("Taille", value: \.size) { Text(formatSize($0.size)) }.width(80)
            TableColumn("Copies", value: \.copies) { row in
                Text(row.copies == 0 ? "—" : "\(row.copies)")
                    .foregroundStyle(row.copies == 1 ? Color.orange : Color.primary)
            }
            .width(55)
            TableColumn("Disques", value: \.diskCount) { Text("\($0.diskCount)") }.width(55)
            TableColumn(noteTitle, value: \.note) { Text($0.note).help($0.note) }
            TableColumn("Média", value: \.media) { Text($0.media).help($0.media) }
        }
        .contextMenu(forSelectionType: FileRow.ID.self) { ids in
            Button("Afficher dans le Finder") { reveal(ids) }
                .disabled(urls(ids).isEmpty)
            Button("Copier le hash") {
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(
                    rows.filter { ids.contains($0.id) }.map(\.hash).joined(separator: "\n"),
                    forType: .string)
            }
        } primaryAction: { reveal($0) }
    }

    private func urls(_ ids: Set<FileRow.ID>) -> [URL] {
        rows.filter { ids.contains($0.id) }.compactMap(model.url(for:))
    }

    private func reveal(_ ids: Set<FileRow.ID>) {
        NSWorkspace.shared.activateFileViewerSelecting(urls(ids))
    }
}
