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
            // Titre bilingue : il doit se trouver même sans comprendre la langue affichée.
            CommandMenu("Langue / Language") {
                Picker("Langue / Language", selection: Binding(
                    get: { AppLanguage.current() }, set: { change(to: $0) })
                ) {
                    Text("Automatique / System").tag(AppLanguage.system)
                    Text("Français").tag(AppLanguage.fr)
                    Text("English").tag(AppLanguage.en)
                }
                .pickerStyle(.inline)
                .labelsHidden()
            }
            CommandGroup(after: .appInfo) {
                Button(tr("Rechercher les mises à jour…")) {
                    Task { await delegate.model.checkForUpdate(silent: false) }
                }
            }
        }
    }

    /// Redémarre l'app pour appliquer la langue, sauf pendant un scan ou une copie.
    private func change(to language: AppLanguage) {
        guard language != AppLanguage.current() else { return }
        language.save()
        if delegate.model.isBusy {
            delegate.model.infoMessage = tr("La langue sera appliquée au prochain lancement.")
            return
        }
        let configuration = NSWorkspace.OpenConfiguration()
        configuration.createsNewApplicationInstance = true
        NSWorkspace.shared.openApplication(at: Bundle.main.bundleURL, configuration: configuration) {
            _, error in
            if error == nil { Task { @MainActor in NSApp.terminate(nil) } }
        }
    }
}
