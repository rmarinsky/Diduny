import AppKit
import ApplicationServices
import Carbon.HIToolbox
import PapugaKit
import SwiftUI

extension SelectionActionRules {
    /// The global mouse events the selection button needs (IDLE-5): the left down and up to see a selection
    /// while the feature is on; while something shows, also the events that dismiss it.
    static func globalMouseMask(enabled: Bool, visible: Bool) -> NSEvent.EventTypeMask {
        var mask: NSEvent.EventTypeMask = []
        if enabled { mask.formUnion([.leftMouseDown, .leftMouseUp]) }
        if visible { mask.formUnion([.leftMouseDown, .leftMouseUp, .rightMouseDown, .otherMouseDown, .scrollWheel]) }
        return mask
    }
}

/// The button that shows after text is selected with the mouse in another app, and its menu: Switch layout,
/// Translate, Translate and Rewrite by the AI provider (the result shows in the menu first), Add to vocabulary, Copy. Both panels never take focus, so the app keeps its selection and the
/// actions work on it. While they show, a key tap takes Return, the arrows and Esc; any other key hides them.
/// It also works on the read-only live transcript in Diduny's own live panel, during a dictation or a meeting:
/// there Translate shows the translation in the menu instead of replacing the text. Never logs the selected text.
@MainActor
final class SelectionActionsController {
    static let shared = SelectionActionsController()

    private struct Selection {
        let text: String
        let bundleID: String?
        let appName: String
        /// The last selected character, AppKit coordinates.
        let end: CGRect
        let converted: String?
        let looksWrongLayout: Bool
        /// Diduny's own read-only text: nothing can be pasted over it.
        let isInDiduny: Bool
        /// Not a selection: text Diduny has just pasted, which ends at the caret, and the styles offered for it.
        var offer: [RewriteStyle]?
    }

    /// What a row marked AI asks the provider for.
    private enum AIRequest {
        case translation
        case style(RewriteStyle)
    }

    private enum Timing {
        static let showDelay: Duration = .milliseconds(150)
        static let logoIn: Duration = .milliseconds(90)
        static let phraseIn: Duration = .milliseconds(110)
        static let phraseHold: Duration = .milliseconds(1500)
        /// The offer after a paste stays this long, then leaves.
        static let offerHold: Duration = .seconds(4)
        static let fold: Duration = .milliseconds(90)
        /// The pointer rests on the button this long and the menu opens.
        static let hoverOpen: Duration = .milliseconds(300)
        /// The pointer left the button and the menu this long ago, and the menu closes.
        static let hoverClose: Duration = .milliseconds(300)
        /// Another row is highlighted this long, and the styles close; the pointer has time to cross to them.
        static let stylesClose: Duration = .milliseconds(200)
        /// No further selecting key this long, and the keyboard selection is done.
        static let keyboardSelection: Duration = .milliseconds(300)
        static let note: Duration = .milliseconds(1500)
        static let fadeOut: TimeInterval = 0.15
    }

    private final class Panel: NSPanel {
        override var canBecomeKey: Bool { false }
        override var canBecomeMain: Bool { false }
    }

    private let settings: SettingsStorage
    private let monitors: GlobalEventMonitoring
    private let model = SelectionActionsModel()
    private var monitor: Any?
    private var localMonitor: Any?
    private var mouseDownPoint: NSPoint?
    /// The mask of the global mouse monitor now; empty when none is installed (IDLE-5).
    private var globalMouseMask: NSEvent.EventTypeMask = []
    private var isStarted = false
    /// The button (or the offer) shows; set by `showChip`, cleared by `hideAll`.
    private var isShowing = false
    private var selection: Selection?
    private var chipPanel: Panel?
    private var menuPanel: Panel?
    /// The Rewrite styles, next to the menu while its Rewrite row is highlighted.
    private let stylesModel = SelectionActionsModel()
    private var stylesPanel: Panel?
    private var stylesTask: Task<Void, Never>?
    private var overStyles = false
    /// Up, Down and Return go to the styles.
    private var stylesFocused = false
    /// The pending show, the reveal, the translation or the note; one at a time.
    private var task: Task<Void, Never>?
    /// The hover dwell that opens the menu, or the delay that closes it.
    private var hoverTask: Task<Void, Never>?
    private var overButton = false
    private var overMenu = false
    /// ⌘⇧4 or ⌘⇧5 was pressed: the next mouse gesture takes the screenshot and leaves the button alone.
    private var takingScreenshot = false
    private var observers: [NSObjectProtocol] = []
    private var keyMonitor: Any?
    /// Shift with a selecting key is down; the button shows when Shift is released.
    private var keyboardSelecting = false
    private var keyboardTask: Task<Void, Never>?
    /// Diduny itself selects the pasted text with Shift and the left arrow: not a selection by the person.
    private var selectingPasted = false
    private var keyTap: CFMachPort?
    private var keyTapSource: CFRunLoopSource?
    /// The UI-test demo shows: the mouse, the keys and other apps do not hide it, so a capture is the same each time.
    private var pinnedForUITesting = false
    /// Each show and hide takes a new number, so a finished fade-out of an old button drops itself.
    private var generation = 0

    init(settings: SettingsStorage = .shared, monitors: GlobalEventMonitoring = NSEventMonitoring()) {
        self.settings = settings
        self.monitors = monitors
    }

    func start() {
        guard !isStarted else { return }
        isStarted = true
        // Another app or Space: the selection the button belongs to is no longer in front.
        let center = NSWorkspace.shared.notificationCenter
        for name in [NSWorkspace.didActivateApplicationNotification, NSWorkspace.activeSpaceDidChangeNotification] {
            observers.append(center.addObserver(forName: name, object: nil, queue: .main) { [weak self] note in
                let app = note.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication
                let bundleID = app?.bundleIdentifier
                MainActor.assumeIsolated {
                    // The screenshot tool may come forward; the button must stay for the shot. A late notice
                    // that the selection's own app came forward is not a change either.
                    guard let self, !self.takingScreenshot, !self.pinnedForUITesting, bundleID == nil || bundleID != self.selection?.bundleID else { return }
                    self.hideAll()
                }
            })
        }
        updateMonitors()
    }

    /// Settings > Mistyping > Selected text was switched: the monitors follow.
    func selectionSettingChanged() {
        guard isStarted else { return }
        updateMonitors()
    }

    /// Only the monitors that can act now (IDLE-5): with the feature on, the left mouse down and up and the
    /// keys; while the button or the offer shows (or a screenshot waits for its mouse-up), the events that
    /// dismiss it too. With the feature off and nothing shown, none: a click or a scroll elsewhere does not
    /// wake Diduny.
    private func updateMonitors() {
        guard isStarted else { return }
        let enabled = settings.selectionActionsEnabled
        let visible = isShowing || takingScreenshot
        let mask = SelectionActionRules.globalMouseMask(enabled: enabled, visible: visible)
        if mask != globalMouseMask {
            if let monitor {
                monitors.remove(monitor)
                self.monitor = nil
            }
            globalMouseMask = mask
            if !mask.isEmpty {
                monitor = monitors.addGlobal(mask) { [weak self] event in
                    MainActor.assumeIsolated { self?.handleMouse(event) }
                }
            }
        }
        // The live panel's transcript: a global monitor never sees Diduny's own windows. A click there also
        // dismisses a shown offer, as before.
        if enabled || visible {
            if localMonitor == nil {
                localMonitor = monitors.addLocal([.leftMouseDown, .leftMouseUp]) { [weak self] event in
                    if event.window is EdgeCommandPanel {
                        MainActor.assumeIsolated { self?.handleMouse(event, inDiduny: true) }
                    }
                    return event
                }
            }
        } else if let localMonitor {
            monitors.remove(localMonitor)
            self.localMonitor = nil
        }
        if enabled {
            if keyMonitor == nil {
                keyMonitor = monitors.addGlobal([.keyDown, .flagsChanged]) { [weak self] event in
                    MainActor.assumeIsolated { self?.handleKeyForSelection(event) }
                }
            }
        } else if let keyMonitor {
            monitors.remove(keyMonitor)
            self.keyMonitor = nil
        }
    }

    // MARK: - Mouse

    /// Global monitors never see clicks in Diduny's own panels, so every click here is elsewhere.
    /// A selection made with the keyboard (Shift with an arrow, Home, End, Page Up or Down, or ⌘A) shows the
    /// button when Shift is released, or 300 ms after the last such key.
    private func handleKeyForSelection(_ event: NSEvent) {
        guard settings.selectionActionsEnabled, !takingScreenshot, !pinnedForUITesting, !selectingPasted else { return }
        if event.type == .flagsChanged {
            if keyboardSelecting, !event.modifierFlags.contains(.shift) { showAfterKeyboardSelection(delay: .zero) }
            return
        }
        let key = SelectionActionRules.key(code: Int64(event.keyCode), command: event.modifierFlags.contains(.command),
                                           shift: event.modifierFlags.contains(.shift))
        switch key {
        case .extendSelection:
            keyboardSelecting = true
            showAfterKeyboardSelection(delay: Timing.keyboardSelection)
        case .modifier:
            break
        default:
            keyboardSelecting = false
            keyboardTask?.cancel()
        }
    }

    private func showAfterKeyboardSelection(delay: Duration) {
        keyboardTask?.cancel()
        keyboardTask = Task { [weak self] in
            try? await Task.sleep(for: delay)
            guard let self, !Task.isCancelled else { return }
            keyboardSelecting = false
            await showForCurrentSelection(mouse: NSEvent.mouseLocation)
        }
    }

    private func handleMouse(_ event: NSEvent, inDiduny: Bool = false) {
        guard !pinnedForUITesting else { return }
        if takingScreenshot {
            if event.type == .leftMouseUp {
                takingScreenshot = false
                updateMonitors()
            }
            return
        }
        switch event.type {
        case .leftMouseDown:
            hideAll()
            mouseDownPoint = NSEvent.mouseLocation
        case .leftMouseUp:
            // A drag is measured between the down and the up (IDLE-5: no drag events are watched).
            let dragged = SelectionActionRules.dragged(from: mouseDownPoint, to: NSEvent.mouseLocation)
            let isSelectionGesture = dragged || event.clickCount >= 2
            mouseDownPoint = nil
            guard isSelectionGesture, settings.selectionActionsEnabled else { return }
            let mouse = NSEvent.mouseLocation
            task?.cancel()
            task = Task { [weak self] in
                try? await Task.sleep(for: Timing.showDelay)
                guard !Task.isCancelled else { return }
                if inDiduny {
                    self?.showForDidunySelection(mouse: mouse)
                } else {
                    await self?.showForCurrentSelection(mouse: mouse)
                }
            }
        default:
            hideAll()
        }
    }

    private func showForCurrentSelection(mouse: NSPoint) async {
        let app = NSWorkspace.shared.frontmostApplication
        let granted = ClipboardService.isAccessibilityGranted()
        let read = granted ? await Task.detached(priority: .userInitiated) { Self.readSelection() }.value : nil
        guard !Task.isCancelled else { return }
        let text = read?.text ?? ""
        guard allowed(text: text, granted: granted, bundleID: app?.bundleIdentifier, isSecureField: read?.isSecure ?? false) else { return }
        let converted = TypingEngineHost.shared.layoutConversion(of: text)?.converted
        let wrongLayout = SelectionActionRules.looksWrongLayout(original: text, converted: converted) {
            VocabularyStore.systemSpellerKnows($0, language: nil)
        }
        let end = read?.end ?? Self.rect(at: mouse)
        present(Selection(
            text: text, bundleID: app?.bundleIdentifier, appName: app?.localizedName ?? "",
            end: end, converted: converted, looksWrongLayout: wrongLayout, isInDiduny: false
        ))
    }

    /// Text selected in the live panel. SwiftUI's selectable text gives its selection only through Copy, so the
    /// selection is copied and the pasteboard put back; the clipboard history records neither.
    private func showForDidunySelection(mouse: NSPoint) {
        let pasteboard = NSPasteboard.general
        let saved = ClipboardService.snapshot(pasteboard)
        let before = pasteboard.changeCount
        ClipboardHistoryService.shared.suspend()
        defer { ClipboardHistoryService.shared.resume() }
        NSApp.sendAction(#selector(NSText.copy(_:)), to: nil, from: nil)
        guard pasteboard.changeCount != before else { return }
        let text = pasteboard.string(forType: .string) ?? ""
        ClipboardService.restore(saved, to: pasteboard)
        guard allowed(text: text, granted: ClipboardService.isAccessibilityGranted(), bundleID: nil, isSecureField: false) else { return }
        present(Selection(text: text, bundleID: nil, appName: "", end: Self.rect(at: mouse),
                          converted: nil, looksWrongLayout: false, isInDiduny: true))
    }

    private func allowed(text: String, granted: Bool, bundleID: String?, isSecureField: Bool) -> Bool {
        let context = SelectionActionRules.Context(
            isEnabled: settings.selectionActionsEnabled,
            accessibilityGranted: granted,
            bundleID: bundleID,
            ownBundleID: Bundle.main.bundleIdentifier,
            hiddenApps: settings.selectionActionsHiddenApps,
            isSecureField: isSecureField,
            text: text
        )
        guard let reason = SelectionActionRules.skipReason(context) else { return true }
        Log.app.debug("[SelectionActions] skipped: \(reason.rawValue, privacy: .public)")
        return false
    }

    /// A line-high rect at the pointer, when the app gives no selection bounds.
    private static func rect(at point: NSPoint) -> CGRect {
        CGRect(x: point.x, y: point.y - 8, width: 1, height: 16)
    }

    private func present(_ selection: Selection) {
        self.selection = selection
        let text = selection.text
        let wrongLayout = selection.looksWrongLayout
        let phrase = SelectionActionRules.phrase(looksWrongLayout: wrongLayout, shownCount: settings.selectionActionsPhraseCount)
        if phrase != nil { settings.selectionActionsPhraseCount += 1 }
        Log.app.info("[SelectionActions] button shown, chars=\(text.count, privacy: .public) wrongLayout=\(wrongLayout, privacy: .public) inDiduny=\(selection.isInDiduny, privacy: .public)")
        showChip(phrase: phrase?.text)
    }

    /// After a dictation or a voice translation is pasted: the button at the caret with a question and a → key.
    /// The right arrow, a click or the pointer opens the styles chosen for that mode in Settings > Styles; a
    /// style replaces the pasted text. Any other key, a click elsewhere or four seconds remove it.
    /// False when nothing is offered: no provider, no styles chosen, or a text too long.
    func offerRewrite(of text: String, translation: Bool, at caret: CGRect) -> Bool {
        let styles = SelectionActionRules.offeredStyles(ids: settings.rewriteOfferStyleIDs(translation: translation), from: settings.rewriteStyles)
            .filter { RewriteService.provider(for: $0, settings: settings) != nil }
        let app = NSWorkspace.shared.frontmostApplication
        guard !styles.isEmpty, text.count <= SelectionActionRules.maxLength, app?.bundleIdentifier != Bundle.main.bundleIdentifier else { return false }
        selection = Selection(text: text, bundleID: app?.bundleIdentifier, appName: app?.localizedName ?? "", end: caret,
                              converted: nil, looksWrongLayout: false, isInDiduny: false, offer: styles)
        Log.app.info("[SelectionActions] rewrite offered after a paste, chars=\(text.count, privacy: .public) translation=\(translation, privacy: .public)")
        showChip(phrase: translation ? String(localized: "Fix or normalize?") : String(localized: "Rewrite?"))
        return true
    }

    /// Selects `text` when it ends at the caret, so a paste goes over it. False when the app does not let the
    /// selection be set, or other text is there. Blocking; call off the main thread.
    nonisolated static func selectBeforeCaret(_ text: String) -> Bool {
        let system = AXUIElementCreateSystemWide()
        AXUIElementSetMessagingTimeout(system, 0.25)
        var focusedRef: CFTypeRef?
        guard AXUIElementCopyAttributeValue(system, kAXFocusedUIElementAttribute as CFString, &focusedRef) == .success,
              let focusedRef, CFGetTypeID(focusedRef) == AXUIElementGetTypeID()
        else { return false }
        let element = focusedRef as! AXUIElement // swiftlint:disable:this force_cast
        var caretRef: CFTypeRef?
        var caret = CFRange()
        guard AXUIElementCopyAttributeValue(element, kAXSelectedTextRangeAttribute as CFString, &caretRef) == .success,
              let caretRef, CFGetTypeID(caretRef) == AXValueGetTypeID(),
              AXValueGetValue(caretRef as! AXValue, .cfRange, &caret), // swiftlint:disable:this force_cast
              caret.length == 0,
              var range = SelectionActionRules.pastedRange(caret: caret.location, length: text.utf16.count),
              let value = AXValueCreate(.cfRange, &range),
              AXUIElementSetAttributeValue(element, kAXSelectedTextRangeAttribute as CFString, value) == .success
        else { return false }
        var selectedRef: CFTypeRef?
        AXUIElementCopyAttributeValue(element, kAXSelectedTextAttribute as CFString, &selectedRef)
        if selectedRef as? String == text { return true }
        AXUIElementSetAttributeValue(element, kAXSelectedTextRangeAttribute as CFString, caretRef)
        return false
    }

    /// For an app that does not let the selection be set (Telegram): Shift with the left arrow, once for each
    /// character of `text`. False when the app then reports other selected text; the selection is dropped.
    /// Blocking; call off the main thread.
    nonisolated static func selectBeforeCaretWithKeys(_ text: String) -> Bool {
        func press(_ key: CGKeyCode, flags: CGEventFlags) {
            for isDown in [true, false] {
                let event = CGEvent(keyboardEventSource: nil, virtualKey: key, keyDown: isDown)
                event?.flags = flags
                event?.post(tap: .cgAnnotatedSessionEventTap)
            }
            usleep(800)
        }
        for _ in 0 ..< text.count { press(123, flags: .maskShift) }
        usleep(80000)
        guard let selected = readSelection().text, !selected.isEmpty, selected != text else { return true }
        press(124, flags: [])
        return false
    }

    /// The focused element's selected text, whether it is a password field, and the selection end.
    /// Blocking; call off the main thread.
    nonisolated static func readSelection() -> (text: String?, isSecure: Bool, end: CGRect?) {
        ChromiumAccessibility.prepareFrontmost()
        let system = AXUIElementCreateSystemWide()
        AXUIElementSetMessagingTimeout(system, 0.25)
        var focusedRef: CFTypeRef?
        guard AXUIElementCopyAttributeValue(system, kAXFocusedUIElementAttribute as CFString, &focusedRef) == .success,
              let focusedRef, CFGetTypeID(focusedRef) == AXUIElementGetTypeID()
        else { return (nil, IsSecureEventInputEnabled(), nil) }
        let element = focusedRef as! AXUIElement // swiftlint:disable:this force_cast
        func string(_ attribute: String) -> String? {
            var ref: CFTypeRef?
            guard AXUIElementCopyAttributeValue(element, attribute as CFString, &ref) == .success else { return nil }
            return ref as? String
        }
        let secure = "AXSecureTextField"
        let isSecure = IsSecureEventInputEnabled() || string(kAXRoleAttribute) == secure || string(kAXSubroleAttribute) == secure
        guard !isSecure else { return (nil, true, nil) }
        return (string(kAXSelectedTextAttribute), false, InplaceTranslationAnchor.selectionEndRect())
    }

    // MARK: - Button

    private func showChip(phrase: String?) {
        hideAll(animated: false)
        guard let selection else { return }
        generation += 1
        model.note = nil
        model.phrase = phrase
        model.scale = settings.selectionActionsButtonScale
        model.showsArrowKey = selection.offer != nil
        model.isOpen = false
        model.logoShown = false
        overButton = false
        overMenu = false
        let panel = chipPanel ?? makePanel(SelectionChipView(model: model, onTap: { [weak self] in self?.openMenu() },
                                                             onHover: { [weak self] in self?.hoverChanged(button: $0) }))
        chipPanel = panel
        panel.ignoresMouseEvents = false
        let size = chipSize(open: phrase != nil)
        panel.setFrame(chipFrame(size: size, end: selection.end), display: true)
        panel.alphaValue = 1
        panel.orderFrontRegardless()
        startKeyTap()
        isShowing = true
        updateMonitors()
        DispatchQueue.main.async { self.model.logoShown = true }
        task = Task { [weak self] in
            guard let self else { return }
            try? await Task.sleep(for: Timing.logoIn)
            guard !Task.isCancelled, phrase != nil else { return fold() }
            model.isOpen = true
            try? await Task.sleep(for: selection.offer == nil ? Timing.phraseIn + Timing.phraseHold : Timing.offerHold)
            guard !Task.isCancelled else { return }
            if selection.offer != nil { return pinnedForUITesting ? () : hideAll() }
            model.isOpen = false
            try? await Task.sleep(for: Timing.fold)
            guard !Task.isCancelled else { return }
            fold()
        }
    }

    /// Only the logo is left, and the panel shrinks to it. The button stays until a click elsewhere, typing,
    /// a scroll or another app.
    private func fold() {
        if let chipPanel, let selection {
            chipPanel.setFrame(chipFrame(size: chipSize(open: false), end: selection.end), display: true)
        }
    }

    /// Resting on the button opens the menu; leaving the button and the menu closes it.
    private func hoverChanged(button: Bool? = nil, menu: Bool? = nil, styles: Bool? = nil) {
        if let button { overButton = button }
        if let menu { overMenu = menu }
        if let styles {
            overStyles = styles
            if styles { stylesTask?.cancel() }
        }
        guard model.note == nil else { return }
        hoverTask?.cancel()
        let menuShown = menuPanel?.isVisible == true
        let closes = SelectionActionRules.closesOnHoverOut(
            overButton: overButton, overMenu: overMenu, overStyles: overStyles, hasResult: model.result != nil
        )
        if overButton, !menuShown {
            hoverTask = Task { [weak self] in
                try? await Task.sleep(for: Timing.hoverOpen)
                guard !Task.isCancelled else { return }
                self?.openMenu()
            }
        } else if menuShown, closes {
            hoverTask = Task { [weak self] in
                try? await Task.sleep(for: Timing.hoverClose)
                guard !Task.isCancelled else { return }
                self?.closeMenu()
            }
        }
    }

    private func closeMenu() {
        menuPanel?.orderOut(nil)
        hideStyles()
    }

    private func chipSize(open: Bool) -> NSSize {
        let probe = SelectionActionsModel()
        probe.logoShown = true
        probe.phrase = model.phrase
        probe.scale = model.scale
        probe.showsArrowKey = model.showsArrowKey
        probe.isOpen = open
        let fitting = NSHostingView(rootView: SelectionChipView(model: probe, onTap: {}, onHover: { _ in }).fixedSize()).fittingSize
        return NSSize(width: ceil(fitting.width), height: ceil(fitting.height))
    }

    /// Above the end of the selection, so it covers neither the selection nor the rest of its line. The offer
    /// after a paste sits after the caret, on its line: no text follows it there.
    private func chipFrame(size: NSSize, end: CGRect) -> NSRect {
        let margin = SelectionChipView.margin
        if selection?.offer != nil {
            return clamped(NSRect(origin: NSPoint(x: end.maxX + 4 - margin, y: end.midY - size.height / 2), size: size), near: end)
        }
        let origin = NSPoint(x: end.maxX - 6 - margin, y: end.maxY + 2 - margin)
        return clamped(NSRect(origin: origin, size: size), near: end)
    }

    // MARK: - Menu

    private func openMenu() {
        guard let selection else { return }
        guard menuPanel?.isVisible != true else { return }
        task?.cancel()
        hoverTask?.cancel()
        model.isOpen = false
        fold()
        model.showsMore = selection.isInDiduny || selection.offer != nil
        model.result = nil
        model.header = "\"\(Self.short(selection.text, 34))\""
        model.rows = selection.offer.map(offerRows) ?? mainRows(for: selection)
        model.highlighted = 0
        // A new hosting view each time replays the menu's open animation.
        let view = SelectionMenuView(model: model, onMore: { [weak self] in self?.showMore() },
                                     onHover: { [weak self] in self?.hoverChanged(menu: $0) },
                                     onHighlight: { [weak self] in self?.highlightChanged() })
        let panel = menuPanel ?? makePanel(view)
        menuPanel = panel
        panel.contentView = Self.hosting(view)
        layoutMenu()
        panel.alphaValue = 1
        panel.orderFrontRegardless()
        startKeyTap()
    }

    /// The menu hangs from the button and grows out of it. Its size is measured on a separate hosting view
    /// at its ideal size: the panel's own view (no sizing options) has not laid out yet and gives too little height.
    private func layoutMenu() {
        guard let menuPanel, let chipPanel, let selection else { return }
        let margin = SelectionMenuView.margin
        let measured = NSHostingView(rootView: SelectionMenuView(model: model, onMore: {}).fixedSize()).fittingSize
        let size = NSSize(width: ceil(measured.width), height: ceil(measured.height))
        let button = chipPanel.frame.insetBy(dx: SelectionChipView.margin, dy: SelectionChipView.margin)
        let place = SelectionActionRules.menuOrigin(
            button: button,
            menu: CGSize(width: size.width - 2 * margin, height: size.height - 2 * margin),
            visible: Self.visibleFrame(near: selection.end)
        )
        model.menuOpensUp = place.opensUp
        let origin = NSPoint(x: place.origin.x - margin, y: place.origin.y - margin)
        menuPanel.setFrame(NSRect(origin: origin, size: size), display: true)
    }

    private func mainRows(for selection: Selection) -> [SelectionActionsModel.Row] {
        SelectionActionRules.actions(for: selection.text, looksWrongLayout: selection.looksWrongLayout)
            .enumerated().map { index, action -> SelectionActionsModel.Row in
                switch action {
                case .switchLayout:
                    .init(id: index, icon: "keyboard", title: String(localized: "Switch layout"),
                          subtitle: selection.converted.map { Self.short($0, 34) }) { [weak self] in self?.switchLayout() }
                case .translate:
                    .init(id: index, icon: "translate", title: String(localized: "Instant Translate"),
                          subtitle: String(localized: "fast, word for word")) { [weak self] in self?.translate() }
                case .translateWithAI:
                    .init(id: index, icon: "translate", title: String(localized: "Translate"),
                          subtitle: settings.rewriteProvider == nil ? String(localized: "Choose an AI provider first")
                              : String(localized: "natural, with your vocabulary"),
                          isAI: true) { [weak self] in self?.runAI(.translation) }
                case .rewrite:
                    .init(id: index, icon: "pencil.line", title: String(localized: "Rewrite"), isAI: true, opensSubmenu: true) { [weak self] in
                        self?.focusStyles()
                    }
                case .addToVocabulary:
                    .init(id: index, icon: "text.badge.plus", title: String(localized: "Add to vocabulary")) { [weak self] in
                        self?.addToVocabulary()
                    }
                case .copy:
                    .init(id: index, icon: "doc.on.doc", title: String(localized: "Copy")) { [weak self] in self?.copy(nil) }
                }
            }
    }

    private func showMore() {
        guard let selection, !selection.isInDiduny else { return }
        model.showsMore = true
        model.rows = [
            .init(id: 0, icon: "eye.slash", title: String(format: String(localized: "Hide in %@"), selection.appName)) { [weak self] in
                self?.hideInApp()
            },
            .init(id: 1, icon: "gearshape", title: String(localized: "Settings…")) { [weak self] in
                self?.hideAll()
                MainWindowController.shared.showWindow(section: .typing)
            }
        ]
        model.highlighted = 0
        layoutMenu()
    }

    /// The styles that Settings > Styles shows in the menu, then "Edit styles".
    private func styleRows() -> [SelectionActionsModel.Row] {
        let styles = settings.rewriteStyles.filter { $0.showsInMenu && $0.isUsable }
        let hasDigits = selection?.offer != nil
        return styles.enumerated().map { index, style in
            .init(id: index, icon: "", emoji: style.emoji, title: style.name, isAI: true,
                  digit: hasDigits && index < 9 ? index + 1 : nil) { [weak self] in self?.runAI(.style(style)) }
        } + [.init(id: styles.count, icon: "gearshape", title: String(localized: "Edit styles")) { [weak self] in
            self?.openStylesSettings()
        }]
    }

    /// The styles chosen for the offer after a paste, then the way to all the others.
    private func offerRows(_ styles: [RewriteStyle]) -> [SelectionActionsModel.Row] {
        styles.enumerated().map { index, style in
            .init(id: index, icon: "", emoji: style.emoji, title: style.name, isAI: true,
                  digit: index < 9 ? index + 1 : nil) { [weak self] in self?.runAI(.style(style)) }
        } + [.init(id: styles.count, icon: "pencil.line", title: String(localized: "Another style")) { [weak self] in
            self?.showStyles()
        }]
    }

    /// "Another style" under a result: the menu itself turns into the styles.
    private func showStyles() {
        hideStyles()
        model.showsMore = true
        model.result = nil
        model.header = String(localized: "Rewrite")
        model.rows = styleRows()
        model.highlighted = 0
        layoutMenu()
    }

    /// The pointer or the arrows moved to a row: the styles show next to the Rewrite row with no click, and
    /// close a moment after another row takes the highlight.
    private func highlightChanged() {
        stylesTask?.cancel()
        let opens = model.rows.first { $0.id == model.highlighted }?.opensSubmenu == true
        if opens { return openStyles() }
        guard stylesPanel?.isVisible == true else { return }
        stylesTask = Task { [weak self] in
            try? await Task.sleep(for: Timing.stylesClose)
            guard let self, !Task.isCancelled, !overStyles else { return }
            hideStyles()
        }
    }

    /// To the right of the menu, its first row level with the Rewrite row; to the left when the screen ends.
    private func openStyles() {
        guard let menuPanel, let selection, stylesPanel?.isVisible != true else { return }
        stylesModel.showsMore = true
        stylesModel.rows = styleRows()
        stylesModel.highlighted = -1
        let view = SelectionMenuView(model: stylesModel, onMore: {}, onHover: { [weak self] in self?.hoverChanged(styles: $0) })
        let panel = stylesPanel ?? makePanel(view)
        stylesPanel = panel
        panel.contentView = Self.hosting(view)
        let margin = SelectionMenuView.margin
        let measured = NSHostingView(rootView: SelectionMenuView(model: stylesModel, onMore: {}).fixedSize()).fittingSize
        let size = NSSize(width: ceil(measured.width), height: ceil(measured.height))
        let menu = menuPanel.frame.insetBy(dx: margin, dy: margin)
        let visible = Self.visibleFrame(near: selection.end)
        let width = size.width - 2 * margin
        let x = menu.maxX + 2 + width <= visible.maxX ? menu.maxX + 2 : menu.minX - 2 - width
        // The panel's own padding is above the first row, as it is above the anchor row's menu.
        let top = menuPanel.frame.maxY - model.submenuAnchor.minY + DS.Space.xs
        let y = max(visible.minY, top - (size.height - 2 * margin))
        panel.setFrame(NSRect(x: x - margin, y: y - margin, width: size.width, height: size.height), display: true)
        panel.alphaValue = 1
        panel.orderFrontRegardless()
    }

    private func hideStyles() {
        stylesTask?.cancel()
        stylesPanel?.orderOut(nil)
        stylesFocused = false
        overStyles = false
    }

    /// Return or the right arrow on Rewrite: the keys now move in the styles.
    private func focusStyles() {
        openStyles()
        stylesFocused = true
        stylesModel.highlighted = 0
    }

    private func openStylesSettings() {
        hideAll()
        MainWindowController.shared.showWindow(section: .styles)
    }

    // MARK: - Actions

    private func switchLayout() {
        hideAll(animated: false)
        Log.app.info("[SelectionActions] switch layout")
        TypingEngineHost.shared.convertSelection()
    }

    private func translate() {
        if selection?.isInDiduny == true { return translateInMenu() }
        hideAll(animated: false)
        Log.app.info("[SelectionActions] translate")
        Task { await InplaceTranslationService.shared.run() }
    }

    /// Diduny's own text cannot be replaced: the menu turns into the translation with Copy.
    private func translateInMenu() {
        guard let source = selection?.text else { return }
        model.showsMore = true
        model.header = String(localized: "Translating…")
        model.result = ""
        model.rows = []
        layoutMenu()
        task?.cancel()
        task = Task { [weak self] in
            let (sourceLanguage, target) = InplaceTranslationService.direction(
                for: source, pair: SettingsStorage.shared.defaultTranslationLanguagePair
            )
            do {
                let translated = try await InplaceTranslationService.withTimeout(seconds: InplaceTranslationService.translationTimeoutSeconds) {
                    try await TextTranslationClient.requestTranslation(sourceText: source, sourceLanguage: sourceLanguage, targetLanguage: target)
                }
                guard let self, !Task.isCancelled else { return }
                model.header = String(localized: "Translation")
                model.result = translated
                model.rows = [.init(id: 0, icon: "doc.on.doc", title: String(localized: "Copy")) { [weak self] in
                    self?.copy(translated)
                }]
                model.highlighted = 0
                layoutMenu()
                Log.app.info("[SelectionActions] translated in the live panel (\(source.count, privacy: .public) chars)")
            } catch {
                guard let self, !Task.isCancelled else { return }
                Log.app.error("[SelectionActions] translation failed: \(String(describing: type(of: error)), privacy: .public)")
                showNote(InplaceTranslationService.toast(for: error).text)
            }
        }
    }

    /// The provider's translation or rewrite shows in the menu first; Replace pastes it over the selection.
    /// With no provider chosen, the row opens Settings > Styles.
    private func runAI(_ request: AIRequest) {
        guard let selection else { return }
        let source = selection.text
        let style: RewriteStyle? = if case let .style(style) = request { style } else { nil }
        guard RewriteService.provider(for: style, settings: settings) != nil else { return openStylesSettings() }
        hideStyles()
        model.showsMore = true
        model.header = style == nil ? String(localized: "Translating…") : String(localized: "Rewriting…")
        model.result = ""
        model.rows = []
        layoutMenu()
        task?.cancel()
        task = Task { [weak self] in
            do {
                let output = try await InplaceTranslationService.withTimeout(seconds: RewriteService.timeoutSeconds) {
                    if let style { try await RewriteService.rewrite(source, style: style) } else { try await RewriteService.translate(source) }
                }
                guard let self, !Task.isCancelled else { return }
                // Pasted text is replaced at once; an app that does not let it be selected gets the result to copy.
                if selection.offer != nil {
                    selectingPasted = true
                    let selected = await Task.detached { Self.selectBeforeCaret(source) || Self.selectBeforeCaretWithKeys(source) }.value
                    selectingPasted = false
                    guard !Task.isCancelled else { return }
                    if selected { return replace(with: output, done: String(localized: "Rewritten · AI")) }
                    showAIResult(output, style: style, isInDiduny: true)
                } else {
                    showAIResult(output, style: style, isInDiduny: selection.isInDiduny)
                }
                Log.app.info("[SelectionActions] AI result shown (\(source.count, privacy: .public) chars)")
            } catch {
                guard let self, !Task.isCancelled else { return }
                Log.app.error("[SelectionActions] AI request failed: \(String(describing: type(of: error)), privacy: .public)")
                showNote(style == nil ? String(localized: "Could not translate") : String(localized: "Could not rewrite"))
            }
        }
    }

    private func showAIResult(_ output: String, style: RewriteStyle?, isInDiduny: Bool) {
        let title = style.map { "\($0.emoji) \($0.name)" } ?? String(localized: "Translation")
        model.showsMore = true
        model.header = String(format: String(localized: "%@ · AI"), title)
        model.result = output
        var rows: [SelectionActionsModel.Row] = []
        if !isInDiduny {
            let done = style == nil ? String(localized: "Translated · AI") : String(localized: "Rewritten · AI")
            rows.append(.init(id: 0, icon: "text.insert", title: String(localized: "Replace")) { [weak self] in
                self?.replace(with: output, done: done)
            })
        }
        if style != nil {
            rows.append(.init(id: rows.count, icon: "pencil.line", title: String(localized: "Another style")) { [weak self] in
                self?.showStyles()
            })
        }
        rows.append(.init(id: rows.count, icon: "doc.on.doc", title: String(localized: "Copy")) { [weak self] in self?.copy(output) })
        model.rows = rows
        model.highlighted = 0
        layoutMenu()
    }

    /// Pastes `text` over the selection, which the app still holds: the panels never took focus. The clipboard
    /// is put back, as after "Translate".
    private func replace(with text: String, done: String) {
        guard let selection, !selection.isInDiduny else { return }
        let app = NSWorkspace.shared.frontmostApplication
        guard app?.bundleIdentifier == selection.bundleID else { return hideAll() }
        let history = ClipboardHistoryService.shared
        history.suspend()
        let snapshot = PasteboardSnapshot.capture()
        ClipboardService.shared.copy(text: text, behavior: .raw, transient: true)
        let changeCount = NSPasteboard.general.changeCount
        Task { [weak self] in
            defer { history.resume() }
            do {
                try await ClipboardService.shared.paste(expectedProcessIdentifier: app?.processIdentifier)
                Log.app.info("[SelectionActions] replaced the selection with the AI result")
                self?.showNote(done)
            } catch {
                Log.app.error("[SelectionActions] replace failed: \(String(describing: type(of: error)), privacy: .public)")
                self?.hideAll()
            }
            // Give the app time to read the pasteboard before it is put back.
            try? await Task.sleep(for: .milliseconds(400))
            if NSPasteboard.general.changeCount == changeCount { snapshot.restore() }
        }
    }

    private func addToVocabulary() {
        guard let selection else { return }
        let word = selection.text.trimmingCharacters(in: .whitespacesAndNewlines)
        let known = settings.speechVocabularyTerms.contains { $0.caseInsensitiveCompare(word) == .orderedSame }
        let result = VocabularyStore.shared.acceptWord(word)
        Log.app.info("[SelectionActions] add to vocabulary ok=\(result.ok, privacy: .public)")
        showNote(known ? String(localized: "Already in your vocabulary")
            : result.ok ? String(localized: "Added to vocabulary") : String(localized: "Could not add this to vocabulary"))
    }

    private func copy(_ text: String? = nil) {
        guard let text = text ?? selection?.text else { return }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
        Log.app.info("[SelectionActions] copy")
        showNote(String(localized: "Copied"))
    }

    private func hideInApp() {
        guard let selection, let bundleID = selection.bundleID else { return hideAll() }
        if !settings.selectionActionsHiddenApps.contains(bundleID) {
            settings.selectionActionsHiddenApps.append(bundleID)
        }
        Log.app.info("[SelectionActions] hidden in an app")
        showNote(String(format: String(localized: "Button hidden in %@"), selection.appName))
    }

    /// The menu closes and the button turns into a short confirmation.
    private func showNote(_ text: String) {
        menuPanel?.orderOut(nil)
        hideStyles()
        stopKeyTap()
        task?.cancel()
        model.note = text
        guard let chipPanel, let selection else { return }
        chipPanel.ignoresMouseEvents = true
        let fitting = NSHostingView(rootView: LogoPill(phase: .done, title: text, isOpen: true, isVisible: true).fixedSize()).fittingSize
        let size = NSSize(width: ceil(fitting.width), height: ceil(fitting.height))
        let origin = NSPoint(x: selection.end.maxX + 6 - LogoPill.margin, y: selection.end.midY - size.height / 2)
        chipPanel.setFrame(clamped(NSRect(origin: origin, size: size), near: selection.end), display: true)
        task = Task { [weak self] in
            try? await Task.sleep(for: Timing.note)
            guard let self, !Task.isCancelled, !pinnedForUITesting else { return }
            hideAll()
        }
    }

    // MARK: - Keys

    /// Return opens the menu; in the menu the arrows move, Return runs the row and Esc closes. Any other key
    /// hides everything and still reaches the app.
    private func handleKey(code: Int64, flags: CGEventFlags) -> Bool {
        guard !pinnedForUITesting else { return false }
        let key = SelectionActionRules.key(code: code, command: flags.contains(.maskCommand), shift: flags.contains(.maskShift))
        switch key {
        case .modifier, .extendSelection:
            // The selection grows; the button moves to its new end when the keys are released.
            return false
        case .screenshot:
            // ⌘⇧3 shoots at once; ⌘⇧4 and ⌘⇧5 wait for a mouse gesture.
            takingScreenshot = code != 20
            return false
        default:
            break
        }
        if takingScreenshot {
            // Esc leaves the screenshot; the button stays.
            if key == .escape { takingScreenshot = false }
            return false
        }
        if menuPanel?.isVisible == true {
            switch key {
            case .up, .down:
                let list = stylesFocused ? stylesModel : model
                guard !list.rows.isEmpty else { return true }
                let step = key == .down ? 1 : list.rows.count - 1
                list.highlighted = (list.highlighted + step) % list.rows.count
                if !stylesFocused { DispatchQueue.main.async { self.highlightChanged() } }
            case .right:
                guard !stylesFocused, model.rows.first(where: { $0.id == model.highlighted })?.opensSubmenu == true else { return true }
                DispatchQueue.main.async { self.focusStyles() }
            case .left:
                stylesFocused = false
                stylesModel.highlighted = -1
            case .escape:
                DispatchQueue.main.async { self.hideAll() }
            case .returnKey:
                let list = stylesFocused ? stylesModel : model
                let row = list.rows.first { $0.id == list.highlighted }
                DispatchQueue.main.async { row?.run() }
            default:
                // A digit runs the style with that number (the offer after a paste).
                if !flags.contains(.maskCommand), let digit = SelectionActionRules.digit(code: code),
                   let row = model.rows.first(where: { $0.digit == digit }) {
                    DispatchQueue.main.async { row.run() }
                    return true
                }
                DispatchQueue.main.async { self.hideAll() }
                return false
            }
            return true
        }
        // The offer after a paste takes only the right arrow: Return there sends the message.
        if model.note == nil, selection?.offer != nil {
            guard key == .right else {
                DispatchQueue.main.async { self.hideAll() }
                return false
            }
            DispatchQueue.main.async { self.openMenu() }
            return true
        }
        if model.note == nil, key == .returnKey, !flags.contains(.maskCommand) {
            DispatchQueue.main.async { self.openMenu() }
            return true
        }
        DispatchQueue.main.async { self.hideAll() }
        return false
    }

    private func startKeyTap() {
        guard keyTap == nil else { return }
        let callback: CGEventTapCallBack = { _, type, event, info in
            guard let info else { return Unmanaged.passUnretained(event) }
            let controller = Unmanaged<SelectionActionsController>.fromOpaque(info).takeUnretainedValue()
            let code = event.getIntegerValueField(.keyboardEventKeycode)
            let flags = event.flags
            let consumed = MainActor.assumeIsolated { () -> Bool in
                if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
                    if let tap = controller.keyTap { CGEvent.tapEnable(tap: tap, enable: true) }
                    return false
                }
                return controller.handleKey(code: code, flags: flags)
            }
            return consumed ? nil : Unmanaged.passUnretained(event)
        }
        guard let tap = CGEvent.tapCreate(
            tap: .cgSessionEventTap,
            place: .headInsertEventTap,
            options: .defaultTap,
            eventsOfInterest: CGEventMask(1 << CGEventType.keyDown.rawValue),
            callback: callback,
            userInfo: Unmanaged.passUnretained(self).toOpaque()
        ) else {
            Log.app.error("[SelectionActions] key tap refused")
            return
        }
        let source = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, tap, 0)
        CFRunLoopAddSource(CFRunLoopGetMain(), source, .commonModes)
        CGEvent.tapEnable(tap: tap, enable: true)
        keyTap = tap
        keyTapSource = source
    }

    private func stopKeyTap() {
        guard let keyTap else { return }
        CGEvent.tapEnable(tap: keyTap, enable: false)
        if let keyTapSource { CFRunLoopRemoveSource(CFRunLoopGetMain(), keyTapSource, .commonModes) }
        CFMachPortInvalidate(keyTap)
        self.keyTap = nil
        keyTapSource = nil
    }

    // MARK: - Panels

    func hideAll(animated: Bool = true) {
        defer {
            isShowing = false
            updateMonitors()
        }
        task?.cancel()
        hoverTask?.cancel()
        stopKeyTap()
        menuPanel?.orderOut(nil)
        hideStyles()
        generation += 1
        guard let chipPanel, chipPanel.isVisible else { return }
        guard animated else { return chipPanel.orderOut(nil) }
        let current = generation
        model.logoShown = false
        NSAnimationContext.runAnimationGroup { context in
            context.duration = Timing.fadeOut
            chipPanel.animator().alphaValue = 0
        } completionHandler: { [weak self] in
            MainActor.assumeIsolated {
                guard let self, self.generation == current else { return }
                chipPanel.orderOut(nil)
            }
        }
    }

    private func makePanel(_ view: some View) -> Panel {
        let panel = Panel(
            contentRect: NSRect(x: 0, y: 0, width: 1, height: 1),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        panel.isFloatingPanel = true
        panel.isOpaque = false
        panel.backgroundColor = .clear
        // The views draw their own shadows; the window's would follow the transparent margin.
        panel.hasShadow = false
        panel.level = .popUpMenu
        panel.isReleasedWhenClosed = false
        panel.hidesOnDeactivate = false
        panel.canHide = false
        panel.animationBehavior = .none
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient, .ignoresCycle]
        // Seen in screenshots and screen recordings (`.none` would hide it from capture).
        panel.sharingType = .readOnly
        panel.contentView = Self.hosting(view)
        return panel
    }

    /// The panel decides the size; a hosting view that resizes its window from inside an animation
    /// re-enters AppKit's layout pass (see `TypingHintPanel`).
    private static func hosting(_ view: some View) -> NSView {
        let hosting = NSHostingView(rootView: view)
        hosting.sizingOptions = []
        return hosting
    }

    private func clamped(_ rect: NSRect, near end: CGRect) -> NSRect {
        let bounds = Self.visibleFrame(near: end)
        var result = rect
        result.origin.x = max(bounds.minX, min(rect.minX, bounds.maxX - rect.width))
        result.origin.y = max(bounds.minY, min(rect.minY, bounds.maxY - rect.height))
        return result
    }

    private static func visibleFrame(near rect: CGRect) -> NSRect {
        let point = NSPoint(x: rect.maxX, y: rect.midY)
        return (NSScreen.screens.first { NSMouseInRect(point, $0.frame, false) } ?? NSScreen.main)?.visibleFrame ?? .zero
    }

    private static func short(_ text: String, _ limit: Int) -> String {
        let line = text.split(whereSeparator: \.isNewline).joined(separator: " ")
        return line.count > limit ? String(line.prefix(limit - 1)) + "…" : line
    }
}

#if DEBUG
    extension SelectionActionsController {
        /// `--ui-testing-open=selectionActions`: the button over demo text, then its menu, as a selection and
        /// a hover would show them. No Accessibility read: the text and its end come from the demo window.
        /// `rewritten`: empty opens the Rewrite styles; a text shows it as the last standard style's result.
        /// No provider runs.
        func showForUITesting(
            text: String, converted: String?, end: CGRect, appName: String, openMenuAfter delay: Duration, rewritten: String? = nil
        ) {
            pinnedForUITesting = true
            present(Selection(text: text, bundleID: nil, appName: appName, end: end, converted: converted,
                              looksWrongLayout: converted != nil, isInDiduny: false))
            Task { [weak self] in
                try? await Task.sleep(for: delay)
                guard let self else { return }
                openMenu()
                guard let rewritten else { return }
                guard rewritten.isEmpty else { return showAIResult(rewritten, style: settings.rewriteStyles.last, isInDiduny: false) }
                model.highlighted = model.rows.first { $0.opensSubmenu }?.id ?? 0
                // The menu lays out first, so the Rewrite row's place is known.
                try? await Task.sleep(for: .milliseconds(300))
                openStyles()
                stylesModel.highlighted = max(0, stylesModel.rows.count - 2)
            }
        }

        /// `--ui-testing-selection=offer`: the offer after a paste at the end of demo text. `styles` opens its
        /// styles with Gen Z chosen, `done` shows the note after the replace. No provider runs.
        func showOfferForUITesting(text: String, end: CGRect, appName: String, stage: String) {
            pinnedForUITesting = true
            let styles = SelectionActionRules.offeredStyles(
                ids: SelectionActionRules.defaultOffer(translation: false) + ["standard.genz"], from: settings.rewriteStyles
            )
            selection = Selection(text: text, bundleID: nil, appName: appName, end: end, converted: nil,
                                  looksWrongLayout: false, isInDiduny: false, offer: styles)
            showChip(phrase: String(localized: "Rewrite?"))
            Task { [weak self] in
                try? await Task.sleep(for: .seconds(1))
                if stage == "styles" {
                    self?.openMenu()
                    self?.model.highlighted = styles.count - 1
                }
                if stage == "done" { self?.showNote(String(localized: "Rewritten · AI")) }
            }
        }
    }
#endif
