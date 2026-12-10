import CoreGraphics
@testable import Diduny
import Testing

struct SystemSettingsNavigatorPlacementTests {
    private let screen = CGRect(x: 0, y: 0, width: 1512, height: 944)
    private let panelSize = CGSize(width: 282, height: 120)

    @Test("Quartz top-left rect converts to AppKit bottom-left coordinates")
    func quartzToAppKitConversion() {
        let quartz = CGRect(x: 200, y: 100, width: 700, height: 600)
        let appKit = SystemSettingsWindowTracker.appKitRect(fromQuartz: quartz, primaryScreenHeight: 982)
        #expect(appKit == CGRect(x: 200, y: 282, width: 700, height: 600))
    }

    @Test("Places navigator to the right of System Settings with a left-pointing arrow when space allows")
    func placesOnRightByDefault() {
        let settings = CGRect(x: 200, y: 180, width: 715, height: 620)
        let result = SystemSettingsWindowTracker.placement(
            settingsFrame: settings,
            panelSize: panelSize,
            visibleFrame: screen
        )
        #expect(result.arrowEdge == .left)
        #expect(result.origin.x == settings.maxX + SystemSettingsWindowTracker.gap)
        let expectedY = settings.maxY - settings.height * SystemSettingsWindowTracker.verticalAnchorFraction - panelSize.height / 2
        #expect(abs(result.origin.y - expectedY) < 0.5)
    }

    @Test("Flips to the left side with a right-pointing arrow when System Settings sits near the right edge")
    func flipsToLeftWhenRightEdgeTight() {
        let settings = CGRect(x: 780, y: 180, width: 715, height: 620)
        let result = SystemSettingsWindowTracker.placement(
            settingsFrame: settings,
            panelSize: panelSize,
            visibleFrame: screen
        )
        #expect(result.arrowEdge == .right)
        #expect(result.origin.x == settings.minX - SystemSettingsWindowTracker.gap - panelSize.width)
    }

    @Test("Falls back inside the top-right visible frame with no arrow when System Settings fills the display")
    func fallsBackInsideWhenFullWidth() {
        let settings = CGRect(x: 0, y: 0, width: 1512, height: 944)
        let result = SystemSettingsWindowTracker.placement(
            settingsFrame: settings,
            panelSize: panelSize,
            visibleFrame: screen
        )
        #expect(result.arrowEdge == .none)
        #expect(result.origin.x == screen.maxX - SystemSettingsWindowTracker.screenMargin - panelSize.width)
        #expect(result.origin.y == screen.maxY - SystemSettingsWindowTracker.screenMargin - panelSize.height)
    }

    @Test("Clipboard History opens centered horizontally under the pointer and clamps inside visibleFrame")
    func historyPalettePlacementNearPointer() {
        let size = CGSize(width: 610, height: 340)
        let centered = HistoryPalettePlacement.origin(
            near: CGPoint(x: 750, y: 600),
            panelSize: size,
            visibleFrame: screen
        )
        #expect(centered == CGPoint(x: 750 - 305, y: 600 - 340 + HistoryPalettePlacement.pointerTopInset))

        // Near bottom-right corner clamps cleanly inside the screen margin.
        let clamped = HistoryPalettePlacement.origin(
            near: CGPoint(x: 1500, y: 40),
            panelSize: size,
            visibleFrame: screen
        )
        #expect(clamped.x == screen.maxX - HistoryPalettePlacement.screenMargin - size.width)
        #expect(clamped.y == screen.minY + HistoryPalettePlacement.screenMargin)
    }

    @MainActor
    @Test("Translation live transcript keeps target-language tokens when a translated phrase arrives mid-session")
    func translationOverlayKeepsMixedLanguageTranscript() {
        let store = LiveDictationOverlayStore()
        store.reset(mode: .translation(targetLanguage: "uk"))
        store.configureOutput(native: .translation(targetLanguage: "uk"), options: [.original, .translation(targetLanguage: "uk")], listensForVoiceCommands: false)

        // 1. User speaks Ukrainian (already target language -> status == "none").
        store.processTokens([
            RealtimeToken(text: "Так, перевірка транскрипту. ", isFinal: true, language: "uk", translationStatus: "none"),
        ])
        #expect(store.displayText == "Так, перевірка транскрипту.")

        // 2. User says an English phrase -> original + translated token arrive.
        store.processTokens([
            RealtimeToken(text: "ready for review", isFinal: true, language: "en", translationStatus: "original"),
            RealtimeToken(text: "готовий до перегляду. ", isFinal: true, language: "uk", translationStatus: "translation"),
        ])
        #expect(store.displayText == "Так, перевірка транскрипту. готовий до перегляду.")

        // 3. User continues speaking Ukrainian -> must keep appending to displayText.
        store.processTokens([
            RealtimeToken(text: "І далі говорю українською.", isFinal: true, language: "uk", translationStatus: "none"),
        ])
        #expect(store.displayText == "Так, перевірка транскрипту. готовий до перегляду. І далі говорю українською.")
    }
}
