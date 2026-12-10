@testable import Diduny
import Testing

/// Output changed during a recording: past the preview limit the panel must not freeze on an old translation.
@MainActor
struct LiveOutputPreviewTests {
    private let english = DictationOutput.translation(targetLanguage: "en")

    private func store(spoken: String) -> LiveDictationOverlayStore {
        let store = LiveDictationOverlayStore()
        store.reset(mode: .voice)
        store.phase = .recording
        store.configureOutput(native: .original, options: [english], listensForVoiceCommands: false)
        store.pickOutput(english)
        store.finalText = spoken
        store.convertedPreview = (output: english, source: "earlier", text: "PREVIEW")
        return store
    }

    @Test("Within the limit the preview shows")
    func withinLimit() {
        #expect(store(spoken: "short").visibleText == "PREVIEW")
    }

    @Test("Past the limit the spoken words keep updating")
    func pastLimit() {
        let spoken = String(repeating: "a", count: LiveDictationOverlayStore.maxPreviewSourceBytes + 1)
        let store = store(spoken: spoken)

        #expect(store.visibleText == spoken)
        #expect(!store.isShowingConvertedPreview)
        #expect(store.panelState.caption == String(localized: "Translation after Stop"))
    }

    @Test("Newly spoken words appear as an untranslated tail while preview catches up")
    func untranslatedTailWhilePreviewInFlight() {
        let store = LiveDictationOverlayStore()
        store.reset(mode: .voice)
        store.phase = .recording
        store.configureOutput(native: .original, options: [english], listensForVoiceCommands: false)
        store.pickOutput(english)
        store.finalText = "Привіт, як справи?"
        store.convertedPreview = (output: english, source: "Привіт,", text: "Hello,")

        #expect(store.visibleText == "Hello,")
        #expect(store.untranslatedTail == "як справи?")
    }

    @Test("Native translation keeps target-language tokens with status none instead of freezing")
    func nativeTranslationIncludesDirectTargetTokens() {
        let uk = DictationOutput.translation(targetLanguage: "uk")
        let store = LiveDictationOverlayStore()
        store.reset(mode: .translation(targetLanguage: "→ UK"))
        store.phase = .recording
        store.configureOutput(native: uk, options: [.original, uk], listensForVoiceCommands: false)
        store.processTokens([
            RealtimeToken(text: "Hello ", isFinal: true, language: "en", translationStatus: "original"),
            RealtimeToken(text: "Привіт ", isFinal: true, language: "uk", translationStatus: "translation"),
            RealtimeToken(text: "як справи?", isFinal: true, language: "uk", translationStatus: "none")
        ])

        #expect(store.displayText == "Привіт як справи?")
        store.pickOutput(.original)
        #expect(store.displayText == "Hello як справи?")
    }

    @Test("Native translation shows provisional spoken words as tail until translated tokens arrive")
    func nativeTranslationProvisionalSpokenTail() {
        let uk = DictationOutput.translation(targetLanguage: "uk")
        let store = LiveDictationOverlayStore()
        store.reset(mode: .translation(targetLanguage: "→ UK"))
        store.phase = .recording
        store.configureOutput(native: uk, options: [.original, uk], listensForVoiceCommands: false)
        store.processTokens([
            RealtimeToken(text: "Hello ", isFinal: true, language: "en", translationStatus: "original"),
            RealtimeToken(text: "Привіт", isFinal: true, language: "uk", translationStatus: "translation"),
            RealtimeToken(text: "everyone here", isFinal: false, language: "en", translationStatus: "original")
        ])

        #expect(store.displayText == "Привіт")
        #expect(store.untranslatedTail == "everyone here")

        // Finalized original words waiting for translation stay visible in the tail until translation arrives.
        store.processTokens([
            RealtimeToken(text: "everyone here.", isFinal: true, language: "en", translationStatus: "original")
        ])
        #expect(store.displayText == "Привіт")
        #expect(store.untranslatedTail == "everyone here.")

        store.processTokens([
            RealtimeToken(text: " усім тут.", isFinal: true, language: "uk", translationStatus: "translation")
        ])
        #expect(store.displayText == "Привіт усім тут.")
        #expect(store.untranslatedTail == nil)
    }
}
