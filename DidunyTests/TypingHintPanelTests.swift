import AppKit
@testable import Diduny
import Testing

@MainActor
@Suite(.serialized)
struct TypingHintPanelTests {
    private static func hintWindows() -> [NSWindow] {
        NSApp.windows.filter { $0.identifier?.rawValue == "typingHint.chip" && $0.isVisible }
    }

    @Test("A second hide during the fade-out still takes the clickable hint off screen")
    func secondHideDuringFadeOrdersOut() async throws {
        let panel = TypingHintPanel(motion: { .current })
        panel.show(.chip(original: "a", candidate: "b", timeToLive: 5, onApply: {}, onDismiss: {}), near: NSPoint(x: 200, y: 200))
        try await Task.sleep(for: .milliseconds(300))
        #expect(Self.hintWindows().count == 1)

        panel.hide()
        panel.hide() // a keystroke during the 0.15 s fade
        try await Task.sleep(for: .milliseconds(600))

        #expect(Self.hintWindows().isEmpty, "an invisible hint left on screen takes the clicks meant for the text field")
        withExtendedLifetime(panel) {}
    }
}
