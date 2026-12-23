import DiskCore
import SwiftUI

struct StatsView: View {
    @Environment(AppModel.self) private var model
    @State private var disk: String?
    @State private var all: [FileRow] = []
    @State private var stats = Stats()
    @State private var loading = false
    @State private var loaded = 0

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                HStack {
                    Picker(tr("Disque"), selection: $disk) {
                        Text(tr("Tous les disques")).tag(String?.none)
                        ForEach(model.disks) { Text($0.name).tag(String?.some($0.uuid)) }
                    }
                    .fixedSize()
                    if loading { ProgressView().controlSize(.small) }
                }
                // Même largeur et même hauteur ; empilées si la fenêtre est étroite.
                ViewThatFits(in: .horizontal) {
                    HStack(spacing: 12) { tiles }.fixedSize(horizontal: false, vertical: true)
                    VStack(spacing: 12) { tiles }
                }
                bars(tr("Redondance"), [stats.unsaved, stats.twice, stats.more, stats.unknown])
                bars(tr("Par type"), stats.categories)
                bars(tr("Formats les plus lourds"), stats.formats)
                if disk == nil, !stats.disks.isEmpty {
                    GroupBox(tr("Sans copie, par disque")) {
                        VStack(spacing: 8) {
                            ForEach(stats.disks) { share in
                                bar(share.total.label, share.unsaved, of: share.total.size)
                            }
                        }
                        .padding(6)
                    }
                }
            }
            .padding()
        }
        .navigationTitle(tr("Statistiques"))
        .task(id: model.revision) {
            loading = true
            all = await model.load { try $0.allFiles() } ?? []
            loaded += 1
            loading = false
        }
        .task(id: [disk ?? "", String(loaded)]) {
            let rows = all
            let selected = disk
            let result = await Task.detached { Stats.compute(rows, disk: selected) }.value
            if !Task.isCancelled { stats = result }
        }
    }

    @ViewBuilder private var tiles: some View {
        tile(tr("Fichiers"), "\(stats.total.files)", formatSize(stats.total.size))
        tile(tr("Sans copie"), formatSize(stats.unsaved.size),
             tr("%@ fichiers · %@", stats.unsaved.files, percent(stats.unsaved.size)),
             warning: stats.unsaved.files > 0)
        tile(tr("Récupérable"), formatSize(stats.duplicates.size),
             tr("%@ doublons sur un disque", stats.duplicates.files))
    }

    private func percent(_ size: Int64) -> String {
        (Double(size) / Double(max(stats.total.size, 1)))
            .formatted(.percent.precision(.fractionLength(0)))
    }

    private func tile(_ title: String, _ value: String, _ detail: String, warning: Bool = false)
        -> some View
    {
        GroupBox {
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 4) {
                    if warning {
                        Image(systemName: "exclamationmark.triangle.fill")
                            .foregroundStyle(.orange)
                    }
                    Text(title).foregroundStyle(.secondary)
                }
                Text(value).font(.title.bold())
                Text(detail).font(.caption).foregroundStyle(.secondary)
            }
            .lineLimit(1)
            .frame(minWidth: 140, maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            .padding(4)
        }
    }

    private func bars(_ title: String, _ shares: [Share]) -> some View {
        GroupBox(title) {
            VStack(spacing: 8) {
                ForEach(shares.filter { $0.files > 0 }) { bar($0.label, $0, of: stats.total.size) }
            }
            .padding(6)
        }
    }

    /// Une seule teinte : la longueur porte la valeur, le texte porte l'identité.
    private func bar(_ label: String, _ share: Share, of total: Int64) -> some View {
        let ratio = Double(share.size) / Double(max(total, 1))
        let detail = tr(
            "%@ · %@ fichiers · %@", formatSize(share.size), share.files,
            ratio.formatted(.percent.precision(.fractionLength(0))))
        return VStack(alignment: .leading, spacing: 3) {
            HStack {
                Text(label).lineLimit(1)
                Spacer(minLength: 8)
                Text(detail).foregroundStyle(.secondary).monospacedDigit().lineLimit(1)
            }
            GeometryReader { space in
                ZStack(alignment: .leading) {
                    Capsule().fill(.quaternary)
                    Capsule().fill(Color.accentColor)
                        .frame(width: share.size > 0 ? max(space.size.width * ratio, 4) : 0)
                }
            }
            .frame(height: 6)
        }
        .contentShape(Rectangle())
        .help("\(label) : \(detail)")
    }
}
