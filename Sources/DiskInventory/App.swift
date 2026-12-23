import AppKit
import DiskCore
import SwiftUI

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    let model = AppModel()

    /// Double-clic sur un fichier .inventaire, ou réception par AirDrop.
    func application(_ application: NSApplication, open urls: [URL]) {
        urls.forEach(model.importInventory)
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.setActivationPolicy(.regular)
        NSApp.activate(ignoringOtherApps: true)
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard model.isBusy else { return .terminateNow }
        showBusyAlert()
        return .terminateCancel
    }
}

@main
struct DiskInventoryApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var delegate

    var body: some Scene {
        Window(tr("Inventaire des disques"), id: "main") {
            ContentView()
                .environment(delegate.model)
                .frame(minWidth: 440, minHeight: 320)
                .background(CloseGuard { delegate.model.isBusy })
                .task {
                    delegate.model.crash = CrashReport.sinceLastLaunch()
                    await delegate.model.checkForUpdate(silent: true)
                }
        }
        .commands {
            CommandGroup(after: .appInfo) {
                Button(tr("Rechercher les mises à jour…")) {
                    Task { await delegate.model.checkForUpdate(silent: false) }
                }
            }
        }
    }
}
