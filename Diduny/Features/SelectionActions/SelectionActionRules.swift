import Foundation

/// The rows of the selected-text menu, in their fixed order.
enum SelectionAction: Equatable {
    case switchLayout
    case translate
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
    case turnedOff, noAccessibility, recording, ownApp, hiddenApp, secureField, empty, tooLong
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
        var isRecording: Bool
        var bundleID: String?
        var ownBundleID: String?
        var hiddenApps: [String]
        var isSecureField: Bool
        var text: String
    }

    static func skipReason(_ context: Context) -> SelectionSkipReason? {
        if !context.isEnabled { return .turnedOff }
        if !context.accessibilityGranted { return .noAccessibility }
        if context.isRecording { return .recording }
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
        actions.append(.translate)
        if (1 ... maxVocabularyWords).contains(words(text).count) { actions.append(.addToVocabulary) }
        actions.append(.copy)
        return actions
    }

    /// The words for this show; nil once `phraseLimit` phrases were shown, and then only the logo appears.
    static func phrase(looksWrongLayout: Bool, shownCount: Int) -> SelectionPhrase? {
        guard shownCount < phraseLimit else { return nil }
        return looksWrongLayout ? .wrongLayout : .ideas
    }
}
