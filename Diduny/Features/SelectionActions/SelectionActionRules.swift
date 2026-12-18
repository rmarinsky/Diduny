import Foundation

/// The rows of the selected-text menu, in their fixed order.
enum SelectionAction: Equatable {
    case switchLayout
    case translate
    /// "Translate" by the chosen AI provider.
    case translateWithAI
    /// Opens the list of rewrite styles.
    case rewrite
    case addToVocabulary
    case copy
}

/// The words the selection button opens with, before it folds to the logo.
enum SelectionPhrase: Equatable {
    case wrongLayout
    case ideas

    var text: String {
        switch self {
        case .wrongLayout: String(localized: "Oops, wrong keyboard")
        case .ideas: String(localized: "Ideas?")
        }
    }
}

/// Why no button shows for a selection; the raw value is logged.
enum SelectionSkipReason: String, Equatable {
    case turnedOff, noAccessibility, ownApp, hiddenApp, secureField, empty, tooLong
}

/// What a key pressed while the button or its menu shows does.
enum SelectionKey: Equatable {
    case returnKey, up, down, escape
    /// Into the Rewrite styles and back.
    case left, right
    /// ⌘⇧3, ⌘⇧4, ⌘⇧5 (also with ⌃): the button stays so it can be in the screenshot.
    case screenshot
    /// A modifier alone (⌘ ⇧ ⌥ ⌃ fn, Caps Lock): the button stays.
    case modifier
    /// Shift with an arrow, Home, End, Page Up or Down (also with ⌥ or ⌘), or ⌘A: the selection changes;
    /// the button stays and shows at the new end.
    case extendSelection
    /// Typing: the button hides and the key reaches the app.
    case other
}

/// What a selection is and what the button and its menu offer for it. No AppKit here.
enum SelectionActionRules {
    static let maxLength = 2000
    static let phraseLimit = 20
    static let maxVocabularyWords = 1
    /// Words checked by the speller when deciding about the layout; a long selection is judged by its start.
    static let checkedWords = 12
    /// Terminal, iTerm2, 1Password, Keychain Access.
    static let defaultHiddenApps = ["com.apple.Terminal", "com.googlecode.iterm2", "com.1password.1password", "com.apple.keychainaccess"]

    struct Context {
        var isEnabled: Bool
        var accessibilityGranted: Bool
        var bundleID: String?
        var ownBundleID: String?
        var hiddenApps: [String]
        var isSecureField: Bool
        var text: String
    }

    static func skipReason(_ context: Context) -> SelectionSkipReason? {
        if !context.isEnabled { return .turnedOff }
        if !context.accessibilityGranted { return .noAccessibility }
        if let bundleID = context.bundleID {
            if bundleID == context.ownBundleID { return .ownApp }
            if context.hiddenApps.contains(bundleID) { return .hiddenApp }
        }
        if context.isSecureField { return .secureField }
        let text = context.text.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty { return .empty }
        if text.count > maxLength { return .tooLong }
        return nil
    }

    static func words(_ text: String) -> [String] {
        text.split(whereSeparator: { $0.isWhitespace }).map(String.init)
    }

    /// True when the text retyped in the other layout has more words the speller knows than the text itself.
    static func looksWrongLayout(original: String, converted: String?, isKnownWord: (String) -> Bool) -> Bool {
        guard let converted, converted != original else { return false }
        func known(_ text: String) -> Int {
            words(text).prefix(checkedWords)
                .map { $0.trimmingCharacters(in: .punctuationCharacters) }
                .filter { !$0.isEmpty && isKnownWord($0) }
                .count
        }
        return known(converted) > known(original)
    }

    static func actions(for text: String, looksWrongLayout: Bool) -> [SelectionAction] {
        var actions: [SelectionAction] = looksWrongLayout ? [.switchLayout] : []
        actions += [.translate, .translateWithAI, .rewrite]
        if (1 ... maxVocabularyWords).contains(words(text).count) { actions.append(.addToVocabulary) }
        actions.append(.copy)
        return actions
    }

    static func key(code: Int64, command: Bool, shift: Bool) -> SelectionKey {
        if shift, [123, 124, 125, 126, 115, 119, 116, 121].contains(code) { return .extendSelection }
        if command, !shift, code == 0 { return .extendSelection }
        switch code {
        case 36, 76: return .returnKey
        case 126: return .up
        case 125: return .down
        case 123: return .left
        case 124: return .right
        case 53: return .escape
        case 54 ... 63: return .modifier
        case 20, 21, 23: return command && shift ? .screenshot : .other
        default: return .other
        }
    }

    /// Where the menu's panel content goes (AppKit coordinates): its top-left at the button's bottom-left, so it
    /// grows out of the logo; above the button when there is no room below. `opensUp` tells the view where to scale from.
    static func menuOrigin(button: CGRect, menu: CGSize, visible: CGRect, gap: CGFloat = 4) -> (origin: CGPoint, opensUp: Bool) {
        let x = max(visible.minX, min(button.minX, visible.maxX - menu.width))
        let below = button.minY - gap - menu.height
        if below >= visible.minY { return (CGPoint(x: x, y: below), false) }
        return (CGPoint(x: x, y: min(button.maxY + gap, visible.maxY - menu.height)), true)
    }

    /// The words for this show; nil once `phraseLimit` phrases were shown, and then only the logo appears.
    /// The pointer left the button, the menu and the styles: the menu closes, but not while the AI writes or
    /// its result shows. A style is chosen in the list next to the menu, so the pointer is outside the menu then.
    static func closesOnHoverOut(overButton: Bool, overMenu: Bool, overStyles: Bool, hasResult: Bool) -> Bool {
        !overButton && !overMenu && !overStyles && !hasResult
    }

    /// A result of more than `resultCardLength` characters, or of several paragraphs, shows as a wide card;
    /// a short one stays in the menu.
    static let resultCardLength = 200
    static func showsResultCard(_ result: String?) -> Bool {
        guard let result else { return false }
        return result.count > resultCardLength || result.contains("\n\n")
    }

    /// The button's size in Settings: 1 is the 28 pt disc.
    static let buttonScales: ClosedRange<Double> = 0.7 ... 1.5
    static let defaultButtonScale = 1.0

    // MARK: - Offer after a paste

    static func defaultOffer(translation: Bool) -> [String] {
        translation ? ["standard.fix", "standard.professional"] : ["standard.friendly", "standard.millennial"]
    }

    /// The chosen styles that still exist and have an instruction, in the order of Settings > Styles.
    static func offeredStyles(ids: [String], from styles: [RewriteStyle]) -> [RewriteStyle] {
        styles.filter { ids.contains($0.id) && $0.isUsable }
    }

    /// The digit of a key in the number row, 1 to 9: it runs that style in the offer's menu.
    static func digit(code: Int64) -> Int? {
        [18, 19, 20, 21, 23, 22, 26, 28, 25].firstIndex(of: code).map { $0 + 1 }
    }

    /// The pasted text ends at the caret: where it starts (UTF-16 units). Nil when it cannot be there.
    static func pastedRange(caret: Int, length: Int) -> CFRange? {
        length > 0 && caret >= length ? CFRange(location: caret - length, length: length) : nil
    }

    /// A drag selection: the pointer moved more than 4 pt between the mouse down and up.
    static func dragged(from start: CGPoint?, to end: CGPoint) -> Bool {
        guard let start else { return false }
        return hypot(end.x - start.x, end.y - start.y) > 4
    }

    static func phrase(looksWrongLayout: Bool, shownCount: Int) -> SelectionPhrase? {
        guard shownCount < phraseLimit else { return nil }
        return looksWrongLayout ? .wrongLayout : .ideas
    }
}
