import AppKit
import DiskCore
import Security

/// Mise à jour depuis les releases GitHub. N'installe qu'une app signée par la même équipe.
enum Updater {
    static let latest = URL(
        string: "https://api.github.com/repos/julsql/disk-inventory/releases/latest")!

    static var currentVersion: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0"
    }

    struct Failure: LocalizedError {
        let errorDescription: String?
        init(_ message: String) { errorDescription = message }
    }

    /// nil s'il n'y a aucune release publiée.
    static func fetchLatest() async throws -> Release? {
        let (data, response) = try await URLSession.shared.data(from: latest)
        let status = (response as? HTTPURLResponse)?.statusCode
        if status == 404 { return nil }
        guard status == 200 else { throw Failure(tr("GitHub a répondu %@.", status ?? 0)) }
        return Release.parse(data)
    }

    /// Équipe qui signe les releases, exigée aussi quand l'app en cours est un build local.
    private static let releaseTeam = "F6YQ7T44NH"

    static var teamIdentifier: String { signingTeam ?? releaseTeam }

    /// Seule une app `.app` peut être remplacée (pas un exécutable lancé par `swift run`).
    static var canInstall: Bool { Bundle.main.bundleURL.pathExtension == "app" }

    /// nil pour un build local (signature ad hoc).
    private static var signingTeam: String? {
        var code: SecCode?
        var staticCode: SecStaticCode?
        var information: CFDictionary?
        guard SecCodeCopySelf([], &code) == errSecSuccess, let code,
              SecCodeCopyStaticCode(code, [], &staticCode) == errSecSuccess, let staticCode,
              SecCodeCopySigningInformation(
                staticCode, SecCSFlags(rawValue: kSecCSSigningInformation), &information)
                == errSecSuccess else { return nil }
        return (information as? [String: Any])?[kSecCodeInfoTeamIdentifier as String] as? String
    }

    private static func verify(_ app: URL, team: String) throws {
        let text = "anchor apple generic and identifier \"fr.julsql.disk-inventory\" "
            + "and certificate leaf[subject.OU] = \"\(team)\""
        var code: SecStaticCode?
        var requirement: SecRequirement?
        let flags = SecCSFlags(rawValue: kSecCSCheckAllArchitectures | kSecCSStrictValidate)
        guard SecStaticCodeCreateWithPath(app as CFURL, [], &code) == errSecSuccess, let code,
              SecRequirementCreateWithString(text as CFString, [], &requirement) == errSecSuccess,
              SecStaticCodeCheckValidity(code, flags, requirement) == errSecSuccess
        else { throw Failure(tr("La signature de la mise à jour est invalide.")) }
    }

    /// Remplace l'app en cours d'exécution puis la relance.
    @MainActor
    static func install(_ release: Release, team: String) async throws {
        let files = FileManager.default
        let target = Bundle.main.bundleURL
        let work = try files.url(
            for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: target,
            create: true)
        defer { try? files.removeItem(at: work) }

        let (download, _) = try await URLSession.shared.download(from: release.asset)
        let unzip = Process()
        unzip.executableURL = URL(fileURLWithPath: "/usr/bin/ditto")
        unzip.arguments = ["-x", "-k", download.path, work.path]
        try unzip.run()
        unzip.waitUntilExit()
        guard unzip.terminationStatus == 0 else { throw Failure(tr("Archive illisible.")) }

        let app = work.appendingPathComponent("Inventaire.app")
        try verify(app, team: team)
        let version = Bundle(url: app)?
            .object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String
        guard let version, Release.isNewer(version, than: currentVersion) else {
            throw Failure(tr("La version téléchargée n'est pas plus récente."))
        }
        _ = try files.replaceItemAt(target, withItemAt: app)

        let relaunch = Process()
        relaunch.executableURL = URL(fileURLWithPath: "/bin/sh")
        relaunch.arguments = ["-c", "sleep 1; open \"$0\"", target.path]
        try relaunch.run()
        NSApp.terminate(nil)
    }
}
