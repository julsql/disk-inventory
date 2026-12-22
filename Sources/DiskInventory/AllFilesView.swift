import DiskCore
import SwiftUI

struct AllFilesView: View {
    @Environment(AppModel.self) private var model
    @State private var filter = FileFilter()
    @State private var all: [FileRow] = []
    @State private var rows: [FileRow] = []
    @State private var loading = false
    @State private var loaded = 0

    private struct Trigger: Hashable {
        let filter: FileFilter
        let loaded: Int
    }

    var body: some View {
        VStack(spacing: 0) {
            TextField("Filtrer par nom ou dossier", text: $filter.text)
                .textFieldStyle(.roundedBorder)
                .padding([.horizontal, .top], 8)
            HStack {
                Picker("", selection: $filter.diskUUID) {
                    Text("Tous les disques").tag(String?.none)
                    ForEach(model.disks) { Text($0.name).tag(String?.some($0.uuid)) }
                }
                Picker("", selection: $filter.category) {
                    ForEach(Category.allCases, id: \.self) { Text($0.rawValue).tag($0) }
                }
                Picker("", selection: $filter.copies) {
                    ForEach(CopyFilter.allCases, id: \.self) { Text($0.rawValue).tag($0) }
                }
            }
            .padding(8)
            FileList(rows: rows, loading: loading, noteTitle: "Erreur")
        }
        .navigationTitle("Tous les fichiers")
        .task(id: model.revision) {
            loading = true
            all = await model.load { try $0.allFiles() } ?? []
            loaded += 1
            loading = false
        }
        .task(id: Trigger(filter: filter, loaded: loaded)) {
            // Attend la fin de la frappe avant de refiltrer.
            try? await Task.sleep(for: .milliseconds(200))
            if !Task.isCancelled { rows = filter.apply(all) }
        }
    }
}
