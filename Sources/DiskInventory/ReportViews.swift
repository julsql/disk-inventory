import DiskCore
import SwiftUI

struct DiskPicker: View {
    @Environment(AppModel.self) private var model
    let title: String
    @Binding var selection: Int64?
    var allLabel = tr("Tous les disques")

    var body: some View {
        Picker(title, selection: $selection) {
            Text(allLabel).tag(Int64?.none)
            ForEach(model.disks) { Text($0.name).tag(Int64?.some($0.id)) }
        }
        .frame(maxWidth: 280)
    }
}

/// Recharge le rapport quand ses paramètres ou les données changent.
struct Report<Key: Hashable>: View {
    @Environment(AppModel.self) private var model
    let key: Key
    var noteTitle = tr("Info")
    let query: @Sendable (Database) throws -> [FileRow]
    @State private var rows: [FileRow] = []
    @State private var loading = false

    private struct Trigger: Hashable {
        let key: Key
        let revision: Int
    }

    var body: some View {
        FileList(rows: rows, loading: loading, noteTitle: noteTitle)
            .task(id: Trigger(key: key, revision: model.revision)) {
                loading = true
                let result = await model.load(query)
                if !Task.isCancelled {
                    rows = result ?? []
                    loading = false
                }
            }
    }
}

struct CompareView: View {
    @State private var first: Int64?
    @State private var second: Int64?
    @State private var kind = Comparison.onlyFirst
    @Environment(AppModel.self) private var model

    private func name(_ id: Int64?, _ fallback: String) -> String {
        model.disks.first { $0.id == id }?.name ?? fallback
    }

    private var kindPicker: some View {
        Picker("", selection: $kind) {
            ForEach(Comparison.allCases, id: \.self) { Text(label($0)).tag($0) }
        }
        .labelsHidden()
    }

    private func label(_ kind: Comparison) -> String {
        switch kind {
        case .onlyFirst: tr("Seulement sur %@", name(first, "A"))
        case .onlySecond: tr("Seulement sur %@", name(second, "B"))
        case .common: tr("Sur les deux")
        case .conflicts: tr("Même chemin, contenu différent")
        }
    }

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                DiskPicker(title: tr("Disque A"), selection: $first, allLabel: tr("Choisir…"))
                DiskPicker(title: tr("Disque B"), selection: $second, allLabel: tr("Choisir…"))
            }
            .padding(8)
            if let first, let second, first != second {
                ViewThatFits(in: .horizontal) {
                    kindPicker.pickerStyle(.segmented).fixedSize()
                    kindPicker.pickerStyle(.menu)
                }
                .padding(.horizontal, 8)
                Report(key: [String(first), String(second), kind.rawValue],
                       noteTitle: kind == .common ? tr("Chemin sur l'autre disque") : tr("Info")) {
                    [kind] in try $0.compare(first, second, kind)
                }
            } else {
                ContentUnavailableView(
                    tr("Choisissez deux disques scannés"), systemImage: "arrow.left.arrow.right")
            }
        }
        .navigationTitle(tr("Comparer"))
        .onAppear {
            if first == nil, model.disks.count >= 2 {
                first = model.disks[0].id
                second = model.disks[1].id
            }
        }
    }
}

struct UnprotectedView: View {
    @State private var disk: Int64?
    @State private var minimum = 2

    private var stepper: some View {
        Stepper(tr("Sur moins de %@ disques", minimum), value: $minimum, in: 2...6)
    }

    var body: some View {
        VStack(spacing: 0) {
            ViewThatFits(in: .horizontal) {
                HStack {
                    DiskPicker(title: tr("Disque"), selection: $disk)
                    stepper.fixedSize()
                }
                VStack(alignment: .leading) {
                    DiskPicker(title: tr("Disque"), selection: $disk)
                    stepper
                }
            }
            .padding(8)
            Report(key: [disk ?? -1, Int64(minimum)], noteTitle: tr("Présent sur")) {
                [disk, minimum] in try $0.underReplicated(disk: disk, minimumDisks: minimum)
            }
        }
        .navigationTitle(tr("Non copiés"))
    }
}

struct DuplicatesView: View {
    @State private var disk: Int64?

    var body: some View {
        VStack(spacing: 0) {
            DiskPicker(title: tr("Disque"), selection: $disk).padding(8)
            Report(key: disk, noteTitle: tr("Sur ce disque")) {
                [disk] in try $0.duplicates(disk: disk)
            }
        }
        .navigationTitle(tr("Doublons sur un même disque"))
    }
}

struct SearchView: View {
    @State private var text = ""
    @State private var submitted = ""

    var body: some View {
        VStack(spacing: 0) {
            TextField(tr("Nom, dossier ou hash, puis Entrée"), text: $text)
                .textFieldStyle(.roundedBorder)
                .onSubmit { submitted = text }
                .padding(8)
            Report(key: submitted) { [submitted] in
                submitted.isEmpty ? [] : try $0.search(submitted)
            }
        }
        .navigationTitle(tr("Recherche"))
    }
}

struct ProblemsView: View {
    @Environment(AppModel.self) private var model
    @State private var failures: [CopyFailure] = []

    var body: some View {
        VSplitView {
            Report(key: 0, noteTitle: tr("Problème")) { try $0.problems() }
                .frame(minHeight: 150)
            if !failures.isEmpty {
                VStack(alignment: .leading) {
                    Text(tr("%@ fichiers non copiés", failures.count)).font(.headline).padding(.horizontal, 8)
                    FailureList(failures: failures)
                }
                .frame(minHeight: 100)
            }
        }
        .task(id: model.revision) {
            failures = await model.load { try $0.copyFailures() } ?? []
        }
        .navigationTitle(tr("Problèmes"))
    }
}
