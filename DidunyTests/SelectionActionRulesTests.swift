@testable import Diduny
import Testing

/// The selection button: when it shows, its words, and the rows of its menu.
struct SelectionActionRulesTests {
    private let known: Set<String> = ["привіт", "hello", "release", "goes", "out"]
    private func isKnown(_ word: String) -> Bool { known.contains(word.lowercased()) }

    private func context(
        text: String = "hello",
        bundleID: String? = "com.apple.TextEdit",
        isSecureField: Bool = false,
        isRecording: Bool = false,
        isEnabled: Bool = true,
        accessibilityGranted: Bool = true
    ) -> SelectionActionRules.Context {
        .init(
            isEnabled: isEnabled, accessibilityGranted: accessibilityGranted, isRecording: isRecording,
            bundleID: bundleID, ownBundleID: "ua.com.rmarinsky.diduny",
            hiddenApps: SelectionActionRules.defaultHiddenApps, isSecureField: isSecureField, text: text
        )
    }

    // MARK: - Wrong layout

    @Test("text typed in the wrong layout: the converted text has more known words")
    func wrongLayout() {
        #expect(SelectionActionRules.looksWrongLayout(original: "ghbdsn", converted: "привіт", isKnownWord: isKnown))
        #expect(SelectionActionRules.looksWrongLayout(original: "ghbdsn,", converted: "привіт,", isKnownWord: isKnown))
    }

    @Test("right text, no other layout or nothing known: not wrong layout")
    func rightLayout() {
        #expect(!SelectionActionRules.looksWrongLayout(original: "hello", converted: "руддщ", isKnownWord: isKnown))
        #expect(!SelectionActionRules.looksWrongLayout(original: "hello", converted: nil, isKnownWord: isKnown))
        #expect(!SelectionActionRules.looksWrongLayout(original: "qwzx", converted: "йцчя", isKnownWord: isKnown))
    }

    // MARK: - Rows

    @Test("wrong layout: Switch layout first, then Translate, Add to vocabulary for one word, Copy")
    func rowsForWrongLayout() {
        #expect(SelectionActionRules.actions(for: "ghbdsn", looksWrongLayout: true)
            == [.switchLayout, .translate, .addToVocabulary, .copy])
    }

    @Test("one word: Translate, Add to vocabulary, Copy")
    func rowsForOneWord() {
        #expect(SelectionActionRules.actions(for: "  Diduny ", looksWrongLayout: false) == [.translate, .addToVocabulary, .copy])
    }

    @Test("two or more words: Translate and Copy only")
    func rowsForLongSelection() {
        #expect(SelectionActionRules.actions(for: "Diduny Co", looksWrongLayout: false) == [.translate, .copy])
        #expect(SelectionActionRules.actions(for: "The release goes out", looksWrongLayout: false) == [.translate, .copy])
        #expect(SelectionActionRules.actions(for: "ghbdsn ghbdsn ghbdsn ghbdsn", looksWrongLayout: true)
            == [.switchLayout, .translate, .copy])
    }

    // MARK: - Phrase

    @Test("the phrase follows the layout, and after 20 shows only the logo appears")
    func phrase() {
        #expect(SelectionActionRules.phrase(looksWrongLayout: true, shownCount: 0) == .wrongLayout)
        #expect(SelectionActionRules.phrase(looksWrongLayout: false, shownCount: 0) == .ideas)
        #expect(SelectionActionRules.phrase(looksWrongLayout: false, shownCount: 19) == .ideas)
        #expect(SelectionActionRules.phrase(looksWrongLayout: false, shownCount: 20) == nil)
        #expect(SelectionActionRules.phrase(looksWrongLayout: true, shownCount: 25) == nil)
    }

    // MARK: - Show or skip

    @Test("a plain selection in an ordinary app shows the button")
    func shows() {
        #expect(SelectionActionRules.skipReason(context()) == nil)
        #expect(SelectionActionRules.skipReason(context(text: String(repeating: "a", count: 2000))) == nil)
    }

    @Test("password fields, hidden apps, Diduny itself, recording, off and no Accessibility skip")
    func skips() {
        #expect(SelectionActionRules.skipReason(context(isSecureField: true)) == .secureField)
        #expect(SelectionActionRules.skipReason(context(bundleID: "com.apple.Terminal")) == .hiddenApp)
        #expect(SelectionActionRules.skipReason(context(bundleID: "com.1password.1password")) == .hiddenApp)
        #expect(SelectionActionRules.skipReason(context(bundleID: "ua.com.rmarinsky.diduny")) == .ownApp)
        #expect(SelectionActionRules.skipReason(context(isRecording: true)) == .recording)
        #expect(SelectionActionRules.skipReason(context(isEnabled: false)) == .turnedOff)
        #expect(SelectionActionRules.skipReason(context(accessibilityGranted: false)) == .noAccessibility)
    }

    @Test("an empty or a longer than 2000 characters selection skips")
    func lengthSkips() {
        #expect(SelectionActionRules.skipReason(context(text: "  \n ")) == .empty)
        #expect(SelectionActionRules.skipReason(context(text: String(repeating: "a", count: 2001))) == .tooLong)
    }

    @Test("the button is on and hides in Terminal, iTerm2, 1Password and Keychain Access until changed")
    @MainActor
    func settingsDefaults() {
        let box = IsolatedSettings("SelectionActionRulesTests")
        #expect(box.settings.selectionActionsEnabled)
        #expect(box.settings.selectionActionsHiddenApps == [
            "com.apple.Terminal", "com.googlecode.iterm2", "com.1password.1password", "com.apple.keychainaccess"
        ])
        #expect(box.settings.selectionActionsPhraseCount == 0)
        box.settings.selectionActionsHiddenApps = []
        box.settings.selectionActionsPhraseCount = 3
        #expect(box.settings.selectionActionsHiddenApps.isEmpty)
        #expect(box.settings.selectionActionsPhraseCount == 3)
    }
}
