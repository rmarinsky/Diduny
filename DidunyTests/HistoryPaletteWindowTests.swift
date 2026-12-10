import AppKit
@testable import Diduny
import Testing

@MainActor
struct HistoryPaletteWindowTests {
    @Test("Clipboard History panel exposes a title and identifier so VoiceOver and UI tests can find a borderless window")
    func panelIsDiscoverable() {
        let panel = NSPanel(
            contentRect: NSRect(x: 0, y: 0, width: 100, height: 100),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        HistoryPaletteWindowChrome.apply(panel)

        #expect(panel.title == HistoryPaletteWindowChrome.title)
        #expect(panel.identifier?.rawValue == HistoryPaletteWindowChrome.identifier)
        #expect(panel.accessibilityIdentifier() == HistoryPaletteWindowChrome.identifier)
        #expect(panel.accessibilityTitle() == HistoryPaletteWindowChrome.title)
    }

    @Test("a later show of the same panel bumps shownCount so search can take the keys again")
    func noteShownBumpsCount() {
        let model = HistoryPaletteModel()
        #expect(model.shownCount == 0)
        model.noteShown()
        model.noteShown()
        #expect(model.shownCount == 2)
    }
}
