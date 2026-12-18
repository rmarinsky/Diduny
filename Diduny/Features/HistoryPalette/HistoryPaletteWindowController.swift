import AppKit
import SwiftUI

private final class HistoryPalettePanel: NSPanel {
    override var canBecomeKey: Bool { true }

    override func sendEvent(_ event: NSEvent) {
        KeyboardFocusRing.shared.note(event)
        super.sendEvent(event)
    }
}

@MainActor
final class HistoryPaletteWindowController: NSObject, NSWindowDelegate {
    static let shared = HistoryPaletteWindowController()

    private var panel: NSPanel?
    private var model: HistoryPaletteModel?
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
        // A copy made since the last (idle-rate) tick is listed at once.
        ClipboardHistoryService.shared.poll()
        KeyboardFocusRing.shared.hide()
        previousApp = NSWorkspace.shared.frontmostApplication
        if let panel {
            model?.noteShown()
            positionNearPointer(panel)
            panel.makeKeyAndOrderFront(nil)
            NSApp.activate(ignoringOtherApps: true)
            return
        }

        let model = HistoryPaletteModel()
        self.model = model
        model.onPicked = { [weak self] in self?.closeAndPaste() }
        let view = HistoryPaletteView(model: model)
        let hostingView = NSHostingView(rootView: view.focusRingOnlyAfterTab())

        let panel = HistoryPalettePanel(
            contentRect: NSRect(origin: .zero, size: hostingView.fittingSize),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        panel.contentView = hostingView
        HistoryPaletteWindowChrome.apply(panel)

        positionNearPointer(panel)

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
        model = nil
    }

    nonisolated func windowWillClose(_: Notification) {
        Task { @MainActor in
            cleanupMonitor()
            panel = nil
            model = nil
        }
    }

    private func positionNearPointer(_ panel: NSPanel) {
        let pointer = NSEvent.mouseLocation
        let screen = NSScreen.screens.first { NSMouseInRect(pointer, $0.frame, false) }
            ?? NSScreen.main
            ?? NSScreen.screens.first
        guard let visibleFrame = screen?.visibleFrame else {
            panel.center()
            return
        }
        let origin = HistoryPalettePlacement.origin(
            near: pointer,
            panelSize: panel.frame.size,
            visibleFrame: visibleFrame
        )
        panel.setFrameOrigin(origin)
    }

    private func cleanupMonitor() {
        if let monitor = eventMonitor {
            NSEvent.removeMonitor(monitor)
            eventMonitor = nil
        }
    }
}

/// Title, identifier and chrome for the borderless Clipboard History panel. UI tests and VoiceOver
/// cannot use a title bar here, so the panel itself carries `AXTitle` and `AXIdentifier`.
enum HistoryPaletteWindowChrome {
    static let identifier = "historyPalette"
    static var title: String { String(localized: "Clipboard history") }

    static func apply(_ panel: NSPanel) {
        panel.title = title
        panel.identifier = NSUserInterfaceItemIdentifier(identifier)
        panel.setAccessibilityIdentifier(identifier)
        panel.setAccessibilityTitle(title)
        panel.isFloatingPanel = true
        panel.hidesOnDeactivate = false
        panel.isReleasedWhenClosed = false
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.animationBehavior = .none
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient]
        panel.isMovable = true
        panel.isMovableByWindowBackground = true
        panel.becomesKeyOnlyIfNeeded = false
    }
}

/// Pure placement math for opening the Clipboard History palette under the mouse cursor,
/// clamped to the active display's visible frame (AppKit coordinates, y up).
enum HistoryPalettePlacement {
    static let screenMargin: CGFloat = 16
    /// Vertical offset so the top search bar sits directly under the pointer.
    static let pointerTopInset: CGFloat = 24

    static func origin(near pointer: CGPoint, panelSize: CGSize, visibleFrame: CGRect) -> CGPoint {
        let inner = visibleFrame.insetBy(dx: screenMargin, dy: screenMargin)
        let x = min(
            max(pointer.x - panelSize.width / 2, inner.minX),
            max(inner.minX, inner.maxX - panelSize.width)
        )
        let y = min(
            max(pointer.y - panelSize.height + pointerTopInset, inner.minY),
            max(inner.minY, inner.maxY - panelSize.height)
        )
        return CGPoint(x: x, y: y)
    }
}
