@testable import Diduny
import Foundation
import Testing

/// Vocabulary words for the offline engines: Apple contextual strings and Parakeet CTC boosting.
struct OfflineVocabularyTests {
    private final class Calls: @unchecked Sendable {
        var parakeet = 0, vocabularyModel = 0, fetch = 0, rescore: [[String]] = []
        var progress: [Double] = []
    }

    @Test("Apple gets the words, cut to its 100 phrases")
    func appleContextualStrings() {
        let terms = (1 ... 150).map { "Term\($0)" }
        #expect(AppleLiveTranscriptionService.contextualStrings(terms) == Array(terms.prefix(100)))
        #expect(AppleLiveTranscriptionService.contextualStrings(["Saqara"]) == ["Saqara"])
        #expect(AppleLiveTranscriptionService.contextualStrings([]).isEmpty)
    }

    @Test("Parakeet gets the person's words, capped")
    func parakeetTerms() throws {
        let defaults = try #require(UserDefaults(suiteName: "OfflineVocabularyTests.\(UUID().uuidString)"))
        let settings = SettingsStorage(defaults: defaults)
        #expect(ParakeetVocabulary.terms(settings: settings).isEmpty)
        settings.speechVocabularyTerms = (1 ... 400).map { "Word\($0)" }
        let terms = ParakeetVocabulary.terms(settings: settings)
        #expect(terms.count == ParakeetVocabulary.termsLimit)
        #expect(terms.first == "Word1")
    }

    @Test("No words: only Parakeet downloads")
    func noWordsNoDownload() async throws {
        let calls = Calls()
        try await ParakeetVocabulary.downloadWithParakeet(
            terms: [], progress: { calls.progress.append($0) },
            parakeet: { calls.parakeet += 1; $0(1) },
            vocabularyModel: { _ in calls.vocabularyModel += 1 }
        )
        #expect(calls.parakeet == 1)
        #expect(calls.vocabularyModel == 0)
        #expect(calls.progress == [1])
        #expect(ParakeetVocabulary.parakeetDownloadBytes(hasWords: false) == ParakeetProvider.downloadBytes)
    }

    @Test("Words: the vocabulary model follows Parakeet in one bar; its failure keeps Parakeet")
    func wordsDownloadBoth() async throws {
        let calls = Calls()
        try await ParakeetVocabulary.downloadWithParakeet(
            terms: ["Saqara"], progress: { calls.progress.append($0) },
            parakeet: { calls.parakeet += 1; $0(1) },
            vocabularyModel: { calls.vocabularyModel += 1; $0(1); throw URLError(.notConnectedToInternet) }
        )
        #expect(calls.parakeet == 1)
        #expect(calls.vocabularyModel == 1)
        #expect(calls.progress.count == 2)
        #expect(calls.progress[0] > 0.8 && calls.progress[0] < 0.85)
        #expect(calls.progress[1] == 1)
        #expect(ParakeetVocabulary.parakeetDownloadBytes(hasWords: true) == 583_000_000)
    }

    @Test("No words: the text is untouched, nothing rescores or downloads")
    func noWordsNoBoost() async {
        let calls = Calls()
        let text = await ParakeetVocabulary.boosted(
            "hello", terms: [], isModelDownloaded: true,
            fetchModel: { calls.fetch += 1 }, rescore: { calls.rescore.append($0); return "x" }
        )
        #expect(text == "hello")
        #expect(calls.fetch == 0)
        #expect(calls.rescore.isEmpty)
    }

    @Test("Model missing: plain text now, the model downloads for next time")
    func missingModelFallsBack() async {
        let calls = Calls()
        let text = await ParakeetVocabulary.boosted(
            "say kara", terms: ["Saqara"], isModelDownloaded: false,
            fetchModel: { calls.fetch += 1 }, rescore: { calls.rescore.append($0); return "x" }
        )
        #expect(text == "say kara")
        #expect(calls.fetch == 1)
        #expect(calls.rescore.isEmpty)
    }

    @Test("Model present: the words rescore the text; a failure keeps the plain text")
    func boostAndFailure() async {
        let calls = Calls()
        let boosted = await ParakeetVocabulary.boosted(
            "say kara", terms: ["Saqara"], isModelDownloaded: true,
            fetchModel: { calls.fetch += 1 }, rescore: { calls.rescore.append($0); return "Saqara" }
        )
        #expect(boosted == "Saqara")
        #expect(calls.rescore == [["Saqara"]])
        let failed = await ParakeetVocabulary.boosted(
            "say kara", terms: ["Saqara"], isModelDownloaded: true,
            fetchModel: { calls.fetch += 1 }, rescore: { _ in nil }
        )
        #expect(failed == "say kara")
        #expect(calls.fetch == 0)
    }

    @Test("Local models shows the vocabulary model in Parakeet's size only for a person with words")
    func tableSize() throws {
        let plain = try #require(LocalModelCatalog.rows(includeParakeet: true).first { $0.id == LocalModelCatalog.parakeetID })
        let withWords = try #require(LocalModelCatalog.rows(includeParakeet: true, parakeetVocabulary: true)
            .first { $0.id == LocalModelCatalog.parakeetID })
        #expect(plain.sizeText == "480 MB")
        #expect(withWords.sizeText == "583 MB")
    }
}
