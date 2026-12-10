import AppKit
import SwiftUI

@MainActor
final class HistoryPaletteWindowController: NSObject, NSWindowDelegate {
    static let shared = HistoryPaletteWindowController()

    private var panel: NSPanel?
    private var eventMonitor: Any?
    /// The app that was frontmost when the window opened; a pick is pasted there.
    private var previousApp: NSRunningApplication?

    override private init() {
        super.init()
    }

    func toggle() {
        if let panel, panel.isVisible {
            closeWindow()
        } else {
            showWindow()
        }
    }

    func showWindow() {
        KeyboardFocusRing.shared.hide()
        previousApp = NSWorkspace.shared.frontmostApplication
        if let panel {
            panel.makeKeyAndOrderFront(nil)
            NSApp.activate(ignoringOtherApps: true)
            return
        }

        let model = HistoryPaletteModel()
        model.onPicked = { [weak self] in self?.closeAndPaste() }
        let view = HistoryPaletteView(model: model)
        let hostingView = NSHostingView(rootView: view.focusRingOnlyAfterTab())

        let panel = FocusRingPanel(
            contentRect: NSRect(origin: .zero, size: hostingView.fittingSize),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )

        panel.title = String(localized: "Clipboard history")
        panel.contentView = hostingView
        panel.isFloatingPanel = true
        panel.hidesOnDeactivate = false
        panel.isReleasedWhenClosed = false
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.animationBehavior = .none
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient]
        panel.isMovableByWindowBackground = true
        panel.becomesKeyOnlyIfNeeded = false

        // Center on screen
        panel.center()

        panel.delegate = self
        self.panel = panel
        panel.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)

        // Close on Escape key; Up and Down move the selection; Return pastes it,
        // also when the search field does not have the focus
        eventMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            if event.keyCode == 53 { // Escape
                self?.closeWindow()
                return nil
            }
            if event.window === panel, event.keyCode == 125 || event.keyCode == 126 { // Down, Up
                model.moveSelection(by: event.keyCode == 125 ? 1 : -1)
                return nil
            }
            if event.window === panel, event.keyCode == 36 || event.keyCode == 76, // Return, keypad Enter
               (panel.firstResponder as? NSTextView)?.hasMarkedText() != true // Return ends an input method composition
            {
                model.pickSelected()
                return nil
            }
            return event
        }
    }

    /// The picked entry is on the clipboard: gives the focus back and pastes. Without the
    /// Accessibility permission the paste throws and the entry stays copied.
    private func closeAndPaste() {
        let target = previousApp
        closeWindow()
        guard let target else { return }
        target.activate()
        Task {
            for _ in 0 ..< 20 where NSWorkspace.shared.frontmostApplication?.processIdentifier != target.processIdentifier {
                try? await Task.sleep(for: .milliseconds(25))
            }
            do {
                try await ClipboardService.shared.paste(expectedProcessIdentifier: target.processIdentifier)
            } catch {
                Log.app.warning("History palette: paste failed, the entry stays copied: \(String(describing: error), privacy: .public)")
            }
        }
    }

    func closeWindow() {
        panel?.close()
        cleanupMonitor()
        panel = nil
    }

    nonisolated func windowWillClose(_: Notification) {
        Task { @MainActor in
            cleanupMonitor()
            panel = nil
        }
    }

    private func cleanupMonitor() {
        if let monitor = eventMonitor {
            NSEvent.removeMonitor(monitor)
            eventMonitor = nil
        }
    }
}
