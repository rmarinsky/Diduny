import Foundation

/// Settings > Styles: the rewrite styles and the provider that runs them.
extension SettingsStorage {
    private enum RewriteKey {
        static let styles = "rewrite.styles"
        static let provider = "rewrite.provider"
        static let model = "rewrite.model."
        static let keepsReady = "rewrite.keepsProviderReady"
        static let dictationStyle = "rewrite.dictationStyle"
        static let offer = "rewrite.offer."
    }

    /// The standard styles in the interface language until the person changes the list.
    var rewriteStyles: [RewriteStyle] {
        get {
            guard let data = defaults.data(forKey: RewriteKey.styles),
                  let styles = try? JSONDecoder().decode([RewriteStyle].self, from: data)
            else { return RewriteStyle.standard(ukrainian: RewritePrompt.interfaceIsUkrainian) }
            return styles
        }
        set { defaults.set(try? JSONEncoder().encode(newValue), forKey: RewriteKey.styles) }
    }

    /// Nil until the person chooses one: Diduny sends text to no provider before that.
    var rewriteProvider: RewriteProvider? {
        get { defaults.string(forKey: RewriteKey.provider).flatMap(RewriteProvider.init) }
        set { defaults.set(newValue?.rawValue, forKey: RewriteKey.provider) }
    }

    /// Empty: the provider's own default model. Claude Code starts on its fastest model.
    func rewriteModel(for provider: RewriteProvider) -> String {
        defaults.string(forKey: RewriteKey.model + provider.rawValue) ?? (provider == .claude ? "haiku" : "")
    }

    func setRewriteModel(_ model: String, for provider: RewriteProvider) {
        defaults.set(model, forKey: RewriteKey.model + provider.rawValue)
    }

    /// "Keep the provider ready": started with the app. On by default.
    var rewriteKeepsProviderReady: Bool {
        get { defaults.object(forKey: RewriteKey.keepsReady) as? Bool ?? true }
        set { defaults.set(newValue, forKey: RewriteKey.keepsReady) }
    }

    /// The style applied to dictated text before it is pasted; nil for none.
    var rewriteDictationStyleID: String? {
        get { defaults.string(forKey: RewriteKey.dictationStyle) }
        set { defaults.set(newValue, forKey: RewriteKey.dictationStyle) }
    }

    /// The styles Diduny offers after a dictation or a voice translation is pasted; none turns the offer off.
    func rewriteOfferStyleIDs(translation: Bool) -> [String] {
        defaults.stringArray(forKey: RewriteKey.offer + (translation ? "translation" : "dictation"))
            ?? SelectionActionRules.defaultOffer(translation: translation)
    }

    func setRewriteOfferStyleIDs(_ ids: [String], translation: Bool) {
        defaults.set(ids, forKey: RewriteKey.offer + (translation ? "translation" : "dictation"))
    }
}
