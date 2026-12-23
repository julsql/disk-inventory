import CryptoKit
import Foundation

enum FileHasher {
    static let chunkSize = 4 * 1024 * 1024

    /// SHA-256 en flux, sans remplir le cache disque.
    static func sha256(of url: URL, onRead: (Int) -> Void = { _ in }) throws -> String {
        let descriptor = open(url.path, O_RDONLY)
        guard descriptor >= 0 else { throw posixError() }
        defer { close(descriptor) }
        _ = fcntl(descriptor, F_NOCACHE, 1)

        var hasher = SHA256()
        let buffer = UnsafeMutableRawBufferPointer.allocate(byteCount: chunkSize, alignment: 16384)
        defer { buffer.deallocate() }
        while true {
            try Task.checkCancellation()
            let count = read(descriptor, buffer.baseAddress, chunkSize)
            if count < 0 { throw posixError() }
            if count == 0 { break }
            hasher.update(bufferPointer: UnsafeRawBufferPointer(rebasing: buffer[0..<count]))
            onRead(count)
        }
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }

    private static func posixError() -> Error {
        NSError(domain: NSPOSIXErrorDomain, code: Int(errno))
    }
}
