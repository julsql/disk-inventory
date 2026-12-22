import Foundation

/// Résumé d'un rapport de crash macOS (`.ips`). Ne reprend que la pile et le type d'erreur :
/// aucun chemin de fichier de l'utilisateur.
public struct CrashReport: Sendable {
    public var date = Date()
    public let version: String
    public let system: String
    public let error: String
    public let location: String
    public let trace: String

    public var summary: String {
        "Version : \(version)\nSystème : \(system)\nErreur : \(error)\n"
            + "Emplacement : \(location)\n\n\(trace)"
    }

    /// Corps attendu par le collecteur `/crash-report`, qui garde la fin d'une trace trop longue :
    /// on tronque ici pour conserver le haut de la pile.
    public func payload(comment: String) -> [String: String] {
        let note = comment.isEmpty ? "" : "\n\nCommentaire : \(comment.prefix(500))"
        let room = max(3000 - note.unicodeScalars.count, 0)
        return [
            "app": "disk-inventory", "version": version, "os": system, "error": error,
            "location": location,
            "trace": String(String.UnicodeScalarView(trace.unicodeScalars.prefix(room))) + note,
        ]
    }

    public static var directory: URL {
        FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Logs/DiagnosticReports")
    }

    /// Dernier crash de `process` survenu après `since`.
    public static func latest(
        process: String, since: Date, in directory: URL = CrashReport.directory
    ) -> CrashReport? {
        let files = (try? FileManager.default.contentsOfDirectory(
            at: directory, includingPropertiesForKeys: [.contentModificationDateKey])) ?? []
        return files
            .filter { $0.lastPathComponent.hasPrefix("\(process)-") && $0.pathExtension == "ips" }
            .compactMap { url -> (URL, Date)? in
                let values = try? url.resourceValues(forKeys: [.contentModificationDateKey])
                guard let date = values?.contentModificationDate, date > since else { return nil }
                return (url, date)
            }
            .max { $0.1 < $1.1 }
            .flatMap { url, date in
                (try? String(contentsOf: url, encoding: .utf8))
                    .flatMap { parse($0) }
                    .map { report in
                        var report = report
                        report.date = date
                        return report
                    }
            }
    }

    /// Un fichier `.ips` contient une ligne d'en-tête JSON puis un objet JSON.
    static func parse(
        _ text: String, home: String = FileManager.default.homeDirectoryForCurrentUser.path
    ) -> CrashReport? {
        let parts = text.split(separator: "\n", maxSplits: 1)
        func json(_ part: Substring) -> [String: Any]? {
            try? JSONSerialization.jsonObject(with: Data(part.utf8)) as? [String: Any]
        }
        guard parts.count == 2, let header = json(parts[0]), let body = json(parts[1]) else {
            return nil
        }
        func hide(_ value: String) -> String { value.replacingOccurrences(of: home, with: "~") }

        let exception = body["exception"] as? [String: Any]
        var error = "\(exception?["type"] ?? "?") \(exception?["signal"] ?? "")"
        var lines: [String] = []
        if let messages = body["asi"] as? [String: [String]] {
            lines += messages.values.flatMap { $0 }
            if let first = lines.first { error += " : \(first)" }
        }
        let images = body["usedImages"] as? [[String: Any]] ?? []
        let threads = body["threads"] as? [[String: Any]] ?? []
        var location = ""
        if let index = body["faultingThread"] as? Int, threads.indices.contains(index),
           let frames = threads[index]["frames"] as? [[String: Any]] {
            for (position, frame) in frames.prefix(30).enumerated() {
                let image = (frame["imageIndex"] as? Int)
                    .flatMap { images.indices.contains($0) ? images[$0]["name"] : nil }
                    as? String ?? "?"
                var call = "\(frame["symbol"] ?? "+\(frame["imageOffset"] ?? "?")")"
                if let file = frame["sourceFile"], let number = frame["sourceLine"] {
                    call += " (\(file):\(number))"
                }
                lines.append("\(position) \(image) \(call)")
                // Première ligne de notre propre code.
                if location.isEmpty, image == header["app_name"] as? String { location = call }
            }
        }
        return CrashReport(
            version: header["app_version"] as? String ?? "?",
            system: "\(header["os_version"] ?? "?") (\(body["cpuType"] ?? "?"))",
            error: hide(error), location: hide(location), trace: hide(lines.joined(separator: "\n")))
    }
}
