import DiskCore
import AppKit
import DiskCore
import SwiftUI

/// Popup expliquant pourquoi on ne peut ni fermer la fenêtre ni quitter.
@MainActor
func showBusyAlert() {
    let alert = NSAlert()
    alert.messageText = tr("Un scan ou une copie est en cours")
    alert.informativeText = tr("Impossible de fermer l'application. Attendez la fin, ou arrêtez le scan (« Arrêter ») ou mettez la copie en pause avant de quitter.")
    alert.addButton(withTitle: "OK")
    alert.runModal()
}

/// Refuse la fermeture de la fenêtre pendant un travail : bouton rouge comme Cmd-W.
struct CloseGuard: NSViewRepresentable {
    let isBusy: @MainActor () -> Bool

    func makeNSView(context: Context) -> NSView { GuardView(isBusy: isBusy) }
    func updateNSView(_ view: NSView, context: Context) {}
}

/// Intercale un délégué de fenêtre qui relaie tout le reste à celui de SwiftUI.
private final class GuardDelegate: NSObject, NSWindowDelegate {
    private weak var original: NSWindowDelegate?
    private let isBusy: @MainActor () -> Bool

    init(original: NSWindowDelegate?, isBusy: @escaping @MainActor () -> Bool) {
        self.original = original
        self.isBusy = isBusy
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        if isBusy() {
            showBusyAlert()
            return false
        }
        return original?.windowShouldClose?(sender) ?? true
    }

    override func responds(to selector: Selector!) -> Bool {
        super.responds(to: selector) || original?.responds(to: selector) == true
    }

    override func forwardingTarget(for selector: Selector!) -> Any? { original }
}

private final class GuardView: NSView {
    private let isBusy: @MainActor () -> Bool
    private var windowDelegate: GuardDelegate?

    init(isBusy: @escaping @MainActor () -> Bool) {
        self.isBusy = isBusy
        super.init(frame: .zero)
    }

    required init?(coder: NSCoder) { nil }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        // Au tour suivant : SwiftUI a alors posé son propre délégué.
        DispatchQueue.main.async { [weak self] in
            guard let self, let window, window.delegate !== windowDelegate else { return }
            windowDelegate = GuardDelegate(original: window.delegate, isBusy: isBusy)
            window.delegate = windowDelegate
        }
    }
}
