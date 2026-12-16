@testable import Diduny
import CoreGraphics
import Testing

/// The selection button: when it shows, its words, and the rows of its menu.
struct SelectionActionRulesTests {
    private let known: Set<String> = ["привіт", "hello", "release", "goes", "out"]
    private func isKnown(_ word: String) -> Bool { known.contains(word.lowercased()) }

    private func context(
        text: String = "hello",
        bundleID: String? = "com.apple.TextEdit",
        isSecureField: Bool = false,
        isEnabled: Bool = true,
        accessibilityGranted: Bool = true
    ) -> SelectionActionRules.Context {
        .init(
            isEnabled: isEnabled, accessibilityGranted: accessibilityGranted,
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

    // MARK: - Hover

    @Test("the pointer outside the button, the menu and the styles closes the menu")
    func hoverOutCloses() {
        #expect(SelectionActionRules.closesOnHoverOut(overButton: false, overMenu: false, overStyles: false, hasResult: false))
        #expect(!SelectionActionRules.closesOnHoverOut(overButton: false, overMenu: true, overStyles: false, hasResult: false))
        #expect(!SelectionActionRules.closesOnHoverOut(overButton: false, overMenu: false, overStyles: true, hasResult: false))
    }

    @Test("a style is chosen next to the menu: the menu stays while the AI writes and while its result shows")
    func hoverOutKeepsAIResult() {
        #expect(!SelectionActionRules.closesOnHoverOut(overButton: false, overMenu: false, overStyles: false, hasResult: true))
    }

    @Test("a long result or one in paragraphs shows as a card; a short one and no result stay in the menu")
    func resultCard() {
        #expect(SelectionActionRules.showsResultCard(String(repeating: "a", count: 201)))
        #expect(SelectionActionRules.showsResultCard("Hi Olena,\n\nThanks."))
        #expect(!SelectionActionRules.showsResultCard(String(repeating: "a", count: 200)))
        #expect(!SelectionActionRules.showsResultCard(""))
        #expect(!SelectionActionRules.showsResultCard(nil))
    }

    // MARK: - Rows

    @Test("wrong layout: Switch layout first, then Translate, Translate with AI, Rewrite, Add to vocabulary for one word, Copy")
    func rowsForWrongLayout() {
        #expect(SelectionActionRules.actions(for: "ghbdsn", looksWrongLayout: true)
            == [.switchLayout, .translate, .translateWithAI, .rewrite, .addToVocabulary, .copy])
    }

    @Test("one word: Translate, Translate with AI, Rewrite, Add to vocabulary, Copy")
    func rowsForOneWord() {
        #expect(SelectionActionRules.actions(for: "  Diduny ", looksWrongLayout: false) == [.translate, .translateWithAI, .rewrite, .addToVocabulary, .copy])
    }

    @Test("two or more words: no Add to vocabulary")
    func rowsForLongSelection() {
        #expect(SelectionActionRules.actions(for: "Diduny Co", looksWrongLayout: false) == [.translate, .translateWithAI, .rewrite, .copy])
        #expect(SelectionActionRules.actions(for: "The release goes out", looksWrongLayout: false) == [.translate, .translateWithAI, .rewrite, .copy])
        #expect(SelectionActionRules.actions(for: "ghbdsn ghbdsn ghbdsn ghbdsn", looksWrongLayout: true)
            == [.switchLayout, .translate, .translateWithAI, .rewrite, .copy])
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

    // MARK: - Keys

    @Test("modifiers alone and the screenshot shortcuts keep the button; typing hides it")
    func keys() {
        for code: Int64 in [54, 55, 56, 57, 58, 59, 60, 61, 62, 63] {
            #expect(SelectionActionRules.key(code: code, command: false, shift: false) == .modifier)
        }
        for code: Int64 in [20, 21, 23] {
            #expect(SelectionActionRules.key(code: code, command: true, shift: true) == .screenshot)
            #expect(SelectionActionRules.key(code: code, command: false, shift: false) == .other, "typing 3, 4, 5")
            #expect(SelectionActionRules.key(code: code, command: true, shift: false) == .other)
        }
        #expect(SelectionActionRules.key(code: 0, command: false, shift: false) == .other, "the letter A")
        #expect(SelectionActionRules.key(code: 36, command: false, shift: false) == .returnKey)
        #expect(SelectionActionRules.key(code: 76, command: false, shift: false) == .returnKey)
        #expect(SelectionActionRules.key(code: 53, command: false, shift: false) == .escape)
        #expect(SelectionActionRules.key(code: 125, command: false, shift: false) == .down)
        #expect(SelectionActionRules.key(code: 126, command: false, shift: false) == .up)
        #expect(SelectionActionRules.key(code: 123, command: false, shift: false) == .left, "into the styles and back; with no menu it moves the caret")
        #expect(SelectionActionRules.key(code: 124, command: false, shift: false) == .right)
    }

    @Test("Shift with an arrow, Home, End, Page Up or Down (with or without ⌘ or ⌥), and ⌘A select")
    func selectingKeys() {
        for code: Int64 in [123, 124, 125, 126, 115, 119, 116, 121] {
            #expect(SelectionActionRules.key(code: code, command: false, shift: true) == .extendSelection)
            #expect(SelectionActionRules.key(code: code, command: true, shift: true) == .extendSelection)
        }
        #expect(SelectionActionRules.key(code: 0, command: true, shift: false) == .extendSelection, "⌘A")
        #expect(SelectionActionRules.key(code: 0, command: false, shift: true) == .other, "typing a capital A")
        #expect(SelectionActionRules.key(code: 0, command: true, shift: true) == .other)
    }

    // MARK: - Menu place

    @Test("the menu hangs from the button's bottom-left, so it grows out of the logo")
    func menuBelowButton() {
        let visible = CGRect(x: 0, y: 0, width: 1000, height: 800)
        let place = SelectionActionRules.menuOrigin(button: CGRect(x: 300, y: 400, width: 42, height: 42),
                                                    menu: CGSize(width: 262, height: 150), visible: visible)
        #expect(place.origin == CGPoint(x: 300, y: 400 - 4 - 150))
        #expect(!place.opensUp)
    }

    @Test("no room below: the menu opens up from the button; it stays on screen sideways")
    func menuAboveButtonAndClamped() {
        let visible = CGRect(x: 0, y: 0, width: 1000, height: 800)
        let place = SelectionActionRules.menuOrigin(button: CGRect(x: 900, y: 60, width: 42, height: 42),
                                                    menu: CGSize(width: 262, height: 150), visible: visible)
        #expect(place.opensUp)
        #expect(place.origin == CGPoint(x: 1000 - 262, y: 60 + 42 + 4))
    }

    // MARK: - Show or skip

    @Test("a plain selection in an ordinary app, or in Diduny's live panel (no app), shows the button")
    func shows() {
        #expect(SelectionActionRules.skipReason(context()) == nil)
        #expect(SelectionActionRules.skipReason(context(bundleID: nil)) == nil)
        #expect(SelectionActionRules.skipReason(context(text: String(repeating: "a", count: 2000))) == nil)
    }

    @Test("password fields, hidden apps, Diduny itself, off and no Accessibility skip")
    func skips() {
        #expect(SelectionActionRules.skipReason(context(isSecureField: true)) == .secureField)
        #expect(SelectionActionRules.skipReason(context(bundleID: "com.apple.Terminal")) == .hiddenApp)
        #expect(SelectionActionRules.skipReason(context(bundleID: "com.1password.1password")) == .hiddenApp)
        #expect(SelectionActionRules.skipReason(context(bundleID: "ua.com.rmarinsky.diduny")) == .ownApp)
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

    // MARK: - Offer after a paste

    @Test("the offer has the chosen styles that exist and have an instruction, in the Settings order")
    func offeredStyles() {
        var empty = RewriteStyle(id: "mine", emoji: "x", name: "Mine", instruction: " ")
        let styles = RewriteStyle.standard(ukrainian: false) + [empty]
        let ids = ["mine", "standard.millennial", "standard.fix", "deleted"]
        #expect(SelectionActionRules.offeredStyles(ids: ids, from: styles).map(\.id) == ["standard.fix", "standard.millennial"])
        empty.instruction = "Do it"
        #expect(SelectionActionRules.offeredStyles(ids: ["mine"], from: [empty]).map(\.id) == ["mine"])
        #expect(SelectionActionRules.offeredStyles(ids: [], from: styles).isEmpty)
    }

    @Test("the default offers are standard styles: friendly ones for a dictation, exact ones for a translation")
    func defaultOffers() {
        let standard = RewriteStyle.standard(ukrainian: true)
        for translation in [false, true] {
            let ids = SelectionActionRules.defaultOffer(translation: translation)
            #expect(SelectionActionRules.offeredStyles(ids: ids, from: standard).count == ids.count)
        }
        #expect(SelectionActionRules.defaultOffer(translation: false) == ["standard.friendly", "standard.millennial"])
        #expect(SelectionActionRules.defaultOffer(translation: true) == ["standard.fix", "standard.professional"])
    }

    @Test("the pasted text is the characters before the caret; nil when fewer are there")
    func pastedRange() {
        let range = SelectionActionRules.pastedRange(caret: 30, length: 12)
        #expect(range?.location == 18)
        #expect(range?.length == 12)
        #expect(SelectionActionRules.pastedRange(caret: 5, length: 12) == nil)
        #expect(SelectionActionRules.pastedRange(caret: 5, length: 0) == nil)
    }

    @Test("the number row gives the digits 1 to 9; other keys give none")
    func digits() {
        #expect([18, 19, 20, 21, 23, 22, 26, 28, 25].map { SelectionActionRules.digit(code: $0) } == [1, 2, 3, 4, 5, 6, 7, 8, 9])
        #expect(SelectionActionRules.digit(code: 29) == nil)
        #expect(SelectionActionRules.digit(code: 124) == nil)
    }
}
