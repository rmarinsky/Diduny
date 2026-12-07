import Foundation
import PapugaKit

struct SpeechTranslationTerm: Equatable {
    var source: String
    var target: String
}

/// What the person told Diduny Cloud to expect (Settings > Languages > Vocabulary and context), sent in the
/// config as `user_context`. The backend merges it into the Soniox `context`; the limits mirror its validation.
struct SpeechUserContext: Equatable {
    static let domainLimit = 200
    static let textLimit = 3000
    static let itemLimit = 80
    static let termsLimit = 300
    static let translationTermsLimit = 200

    var domain = ""
    var text = ""
    var terms: [String] = []
    var translationTerms: [SpeechTranslationTerm] = []

    /// Trimmed, deduplicated and cut to the limits; nil when nothing is left. The glossary goes only with translation.
    func payload(translation: Bool) -> [String: Any]? {
        var result: [String: Any] = [:]
        let domain = Self.clamp(domain, Self.domainLimit)
        if !domain.isEmpty { result["domain"] = domain }
        let text = Self.clamp(text, Self.textLimit)
        if !text.isEmpty { result["text"] = text }

        var seen = Set<String>()
        let terms = terms.map { Self.clamp($0, Self.itemLimit) }
            .filter { !$0.isEmpty && seen.insert($0.lowercased()).inserted }
            .prefix(Self.termsLimit)
        if !terms.isEmpty { result["terms"] = Array(terms) }

        if translation {
            var seenSources = Set<String>()
            let pairs = translationTerms
                .map { (Self.clamp($0.source, Self.itemLimit), Self.clamp($0.target, Self.itemLimit)) }
                .filter { !$0.0.isEmpty && !$0.1.isEmpty && seenSources.insert($0.0.lowercased()).inserted }
                .prefix(Self.translationTermsLimit)
                .map { ["source": $0.0, "target": $0.1] }
            if !pairs.isEmpty { result["translation_terms"] = pairs }
        }
        return result.isEmpty ? nil : result
    }

    /// Adds `user_context` to a Diduny Cloud config; a config with `translation` also gets the glossary.
    func apply(to config: inout [String: Any]) {
        if let payload = payload(translation: config["translation"] != nil) {
            config["user_context"] = payload
        }
    }

    /// Term count and size of the config's `user_context` for the log: the words are personal data.
    static func logSummary(of config: [String: Any]) -> String {
        guard let payload = config["user_context"] as? [String: Any] else { return "none" }
        let terms = (payload["terms"] as? [String])?.count ?? 0
        let bytes = (try? JSONSerialization.data(withJSONObject: payload).count) ?? 0
        return "terms=\(terms) bytes=\(bytes)"
    }

    /// The person's vocabulary for every engine: their words, then what their replacements write
    /// ("Сакара" → "Saqara" adds "Saqara"). Case-insensitive duplicates keep the first.
    static func vocabularyTerms(settings: SettingsStorage = .shared) -> [String] {
        var seen = Set<String>()
        return (settings.speechVocabularyTerms + settings.typingCustomReplaceRules.map(\.target))
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty && !SecretFilter.looksSecret($0) && seen.insert($0.lowercased()).inserted }
    }

    /// From Settings: the person's words, then Diduny's built-in names, then the meeting's attendees.
    static func current(calendarMeeting: CalendarMeeting? = nil, settings: SettingsStorage = .shared) -> SpeechUserContext {
        let meeting = settings.speechUsesCalendarContext ? calendarMeeting : nil
        // Attendees with only an email give no spoken name.
        let attendees = meeting?.attendees?.compactMap { $0.name?.nilIfBlank }.filter { !$0.contains("@") } ?? []
        // Nothing secret-looking leaves the Mac (SecretFilter): terms and glossary pairs are dropped,
        // free text loses the secret words.
        return SpeechUserContext(
            domain: SecretFilter.redacted(settings.speechDomain),
            text: meeting?.title.nilIfBlank.map { SecretFilter.redacted("Meeting: \($0)") } ?? "",
            terms: (vocabularyTerms(settings: settings)
                + ProtectedLexiconService.shared.vocabularyHints(language: nil, limit: termsLimit)
                + attendees).filter { !SecretFilter.looksSecret($0) },
            translationTerms: settings.speechTranslationTerms
                .filter { !SecretFilter.looksSecret($0.source) && !SecretFilter.looksSecret($0.target) }
        )
    }

    private static func clamp(_ value: String, _ limit: Int) -> String {
        String(value.trimmingCharacters(in: .whitespacesAndNewlines).prefix(limit))
            .trimmingCharacters(in: .whitespacesAndNewlines)
    }
}
