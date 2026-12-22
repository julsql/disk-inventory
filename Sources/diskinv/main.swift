import DiskCore
import Foundation

let arguments = Array(CommandLine.arguments.dropFirst())
let paths = arguments.dropFirst().filter { $0 != "--verify" }

guard arguments.first == "scan", !paths.isEmpty else {
    print("Usage : diskinv scan [--verify] /Volumes/Disque [...]")
    exit(1)
}

for path in paths {
    guard let volume = Volume.mounted().first(where: { $0.root.path == path }) else {
        print("Volume introuvable : \(path)")
        exit(1)
    }
    print("Scan de \(volume.name)…")
    let report = try await Scanner(database: Database()).scan(
        volume, verify: arguments.contains("--verify"),
        progress: { progress in
        guard !progress.listing else { return }
        let percent = progress.totalBytes > 0
            ? Double(progress.doneBytes) / Double(progress.totalBytes) * 100 : 100
        print(String(format: "\r%d/%d fichiers, %.1f %%", progress.doneFiles,
                     progress.totalFiles, percent), terminator: "")
        fflush(stdout)
    })
    print("\n\(report.files) fichiers, \(report.hashed) lus, \(report.errors) erreurs, "
        + "\(report.corrupted) corrompus, \(report.removed) disparus, "
        + "\(report.unreadableFolders) dossiers illisibles")
}
