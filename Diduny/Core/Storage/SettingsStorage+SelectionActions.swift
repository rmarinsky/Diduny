import Foundation

/// The button that shows when text is selected with the mouse (Settings > Mistyping > Selected text).
extension SettingsStorage {
    private enum SelectionActionsKey {
        static let enabled = "selectionActions.enabled"
        static let hiddenApps = "selectionActions.hiddenApps"
        static let phraseCount = "selectionActions.phraseCount"
        static let buttonScale = "selectionActions.buttonScale"
    }

    /// "Show a button when I select text": on until the user turns it off.
    var selectionActionsEnabled: Bool {
        get { defaults.object(forKey: SelectionActionsKey.enabled) as? Bool ?? true }
        set { defaults.set(newValue, forKey: SelectionActionsKey.enabled) }
    }

    /// Bundle IDs of the apps where the button never shows.
    var selectionActionsHiddenApps: [String] {
        get { defaults.stringArray(forKey: SelectionActionsKey.hiddenApps) ?? SelectionActionRules.defaultHiddenApps }
        set { defaults.set(newValue, forKey: SelectionActionsKey.hiddenApps) }
    }

    /// "Button size": the logo and the words grow and shrink together.
    var selectionActionsButtonScale: Double {
        get {
            let stored = defaults.object(forKey: SelectionActionsKey.buttonScale) as? Double ?? SelectionActionRules.defaultButtonScale
            return min(max(stored, SelectionActionRules.buttonScales.lowerBound), SelectionActionRules.buttonScales.upperBound)
        }
        set { defaults.set(newValue, forKey: SelectionActionsKey.buttonScale) }
    }

    /// How many times the button opened with words; after `SelectionActionRules.phraseLimit` only the logo shows.
    var selectionActionsPhraseCount: Int {
        get { defaults.integer(forKey: SelectionActionsKey.phraseCount) }
        set { defaults.set(newValue, forKey: SelectionActionsKey.phraseCount) }
    }
}
