import Foundation

public struct Release: Sendable, Equatable {
    public let version: String
    public let asset: URL
    public let page: URL

    private struct Payload: Decodable {
        struct Asset: Decodable {
            let name: String
            let browser_download_url: URL
        }
        let tag_name: String
        let html_url: URL
        let assets: [Asset]
    }

    /// Réponse de l'API GitHub `releases/latest` ; nil si elle n'a pas de zip téléchargeable.
    public static func parse(_ data: Data) -> Release? {
        guard let payload = try? JSONDecoder().decode(Payload.self, from: data),
              let zip = payload.assets.first(where: { $0.name.hasSuffix(".zip") }),
              zip.browser_download_url.scheme == "https",
              zip.browser_download_url.host == "github.com" else { return nil }
        return Release(
            version: payload.tag_name,
            asset: zip.browser_download_url, page: payload.html_url)
    }

    public static func isNewer(_ candidate: String, than current: String) -> Bool {
        var a = candidate.split(separator: ".").map { Int($0) ?? 0 }
        var b = current.split(separator: ".").map { Int($0) ?? 0 }
        while a.count < b.count { a.append(0) }
        while b.count < a.count { b.append(0) }
        return b.lexicographicallyPrecedes(a)
    }
}
