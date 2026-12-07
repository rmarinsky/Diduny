@testable import Diduny
import Foundation
import PapugaKit
import Testing

/// Nothing that looks like an email, key, token, password or card number leaves the Mac as speech context.
struct SecretFilterTests {
    /// Built from parts, so the repo's own secret scanners do not flag the fixtures.
    static let secrets: [String] = [
        "Summer" + "_2024",
        "dop" + "_v1_" + "9f3c2a7b1e8d4c6f0a5b2e9d7c3f1a8b6e4d2c0f9a7b5e3d1c8f6a4b2e0d9c7a",
        "roman@example.com",
        "https://user:pass@host.io/x",
        "sk-proj-AbCdEf0123456789xyz",
        "sk_" + "live_" + "51HxYzAbCdEf0123",
        "gh" + "p_" + "0123456789abcdefABCDEF0123456789abcd",
        "github_pat_11ABCDEFG0123456789",
        "xo" + "xb-" + "1234567890-abcdefghij",
        "AKIAIOSFODNN7EXAMPLE",
        "AIzaSyA1234567890abcdefghijklmnopqrstu",
        "gl" + "pat-" + "abcdefghij0123456789",
        ["eyJhbGciOiJIUzI1NiJ9", "eyJzdWIiOiIxIn0", "c2lnbmF0dXJl"].joined(separator: "."),
        "-----BEGIN PRIVATE KEY-----",
        "4111 1111 1111 1111",
        "P@ssw0rd!2024",
        "Xk9fQ2vL8mN3pR7tZ1",
        "9f86d081884c7d659a2feaa0c55ad015",
    ]

    @Test("Secrets are caught", arguments: secrets)
    func caught(_ text: String) {
        #expect(SecretFilter.looksSecret(text))
    }

    @Test("Ordinary vocabulary passes", arguments: [
        "Saqara", "SIRET", "yoy", "Opps", "Opportunity Loader", "Марінський", "пул-реквест",
        "iPhone 15", "Fly.io", "GPT-4o", "WayForPay", "macOS app", "Meeting: Weekly sync 2026",
        "Next.js", "B2B", "COVID-19", "gpt_4o_mini", "customer_2026_portal",
    ])
    func passes(_ text: String) {
        #expect(!SecretFilter.looksSecret(text))
    }

    @Test("Free text keeps its words and loses only the secret ones")
    func redactsFreeText() {
        #expect(SecretFilter.redacted("Meeting: Sync with roman@example.com key sk-proj-AbCdEf0123456789xyz")
            == "Meeting: Sync with key")
    }

    @Test("Context from Settings never carries a secret to any engine")
    @MainActor
    func contextDropsSecrets() throws {
        let defaults = try #require(UserDefaults(suiteName: "SecretFilterTests.\(UUID().uuidString)"))
        let settings = SettingsStorage(defaults: defaults)
        settings.speechVocabularyTerms = ["Saqara", "roman@example.com", "P@ssw0rd!2024"]
        settings.typingCustomReplaceRules = [
            CustomAutoReplaceRule(source: "кей", target: "sk-proj-AbCdEf0123456789xyz", createdAt: Date()),
        ]
        settings.speechDomain = "Billing gh" + "p_" + "0123456789abcdefABCDEF0123456789abcd"

        #expect(SpeechUserContext.vocabularyTerms(settings: settings) == ["Saqara"])
        let context = SpeechUserContext.current(settings: settings)
        #expect(context.domain == "Billing")
        #expect(!context.terms.contains { SecretFilter.looksSecret($0) })
    }
}
