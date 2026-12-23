import DiskCore
import SwiftUI

enum Section: String, CaseIterable, Identifiable {
    case disks = "Disques"
    case files = "Tous les fichiers"
    case compare = "Comparer"
    case unprotected = "Non copiés"
    case duplicates = "Doublons"
    case copies = "Copies"
    case search = "Recherche"
    case stats = "Statistiques"
    case problems = "Problèmes"

    var id: Self { self }
    var icon: String {
        switch self {
        case .disks: "externaldrive"
        case .stats: "chart.bar"
        case .files: "list.bullet.indent"
        case .compare: "arrow.left.arrow.right"
        case .unprotected: "exclamationmark.shield"
        case .duplicates: "doc.on.doc"
        case .copies: "arrow.right.doc.on.clipboard"
        case .search: "magnifyingglass"
        case .problems: "exclamationmark.triangle"
        }
    }
}

struct ContentView: View {
    @Environment(AppModel.self) private var model
    @State private var section: Section? = .disks

    var body: some View {
        @Bindable var model = model
        NavigationSplitView {
            List(Section.allCases, selection: $section) { item in
                Label(tr(item.rawValue), systemImage: item.icon).tag(item)
            }
            .navigationSplitViewColumnWidth(min: 140, ideal: 180)
            .safeAreaInset(edge: .bottom) {
                if let update = model.update {
                    Button(tr("Passer en %@", update.version)) { model.showUpdate = true }
                        .padding(8)
                }
            }
        } detail: {
            switch section ?? .disks {
            case .disks: DisksView()
            case .stats: StatsView()
            case .files: AllFilesView()
            case .compare: CompareView()
            case .unprotected: UnprotectedView()
            case .duplicates: DuplicatesView()
            case .copies: CopiesView()
            case .search: SearchView()
            case .problems: ProblemsView()
            }
        }
        .background {
            Color.clear.sheet(item: $model.copyRequest) { CopySheet(request: $0) }
        }
        .background {
            Color.clear.sheet(isPresented: Binding(
                get: { model.failureReport != nil },
                set: { if !$0 { model.failureReport = nil } })
            ) {
                if let job = model.failureReport { FailureSheet(job: job) }
            }
        }
        .sheet(isPresented: Binding(
            get: { model.showUpdate || model.crash != nil },
            set: { if !$0 { model.crash = nil; model.showUpdate = false } })
        ) {
            if let crash = model.crash {
                CrashView(report: crash)
            } else if let update = model.update {
                UpdateView(release: update)
            }
        }
        .alert(tr("Erreur"), isPresented: Binding(
            get: { model.errorMessage != nil }, set: { if !$0 { model.errorMessage = nil } })
        ) {
            Button("OK") {}
        } message: {
            Text(model.errorMessage ?? "")
        }
        .alert(tr("Information"), isPresented: Binding(
            get: { model.infoMessage != nil }, set: { if !$0 { model.infoMessage = nil } })
        ) {
            Button("OK") {}
        } message: {
            Text(model.infoMessage ?? "")
        }
    }
}
