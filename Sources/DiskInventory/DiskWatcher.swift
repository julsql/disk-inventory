import DiskArbitration
import Foundation

/// Signale tout périphérique qui apparaît ou disparaît, même non monté (débranchement,
/// éjection depuis le Finder), ce que les notifications de montage ne voient pas.
@MainActor
final class DiskWatcher {
    private let session = DASessionCreate(kCFAllocatorDefault)
    private let onChange: @MainActor () -> Void

    /// L'instance doit vivre aussi longtemps que l'app : DiskArbitration la référence.
    init(onChange: @escaping @MainActor () -> Void) {
        self.onChange = onChange
        guard let session else { return }
        let callback: DADiskAppearedCallback = { _, context in
            guard let context else { return }
            // La session est servie sur la file principale.
            MainActor.assumeIsolated {
                Unmanaged<DiskWatcher>.fromOpaque(context).takeUnretainedValue().onChange()
            }
        }
        let context = Unmanaged.passUnretained(self).toOpaque()
        DARegisterDiskAppearedCallback(session, nil, callback, context)
        DARegisterDiskDisappearedCallback(session, nil, callback, context)
        DASessionSetDispatchQueue(session, .main)
    }
}
