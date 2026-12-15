import FluidAudio
import Foundation

/// The person's Vocabulary words for Parakeet: FluidAudio rescores the transcript with the small CTC model
/// parakeet-ctc-110m (NVIDIA, Core ML by FluidInference, CC BY 4.0). The model downloads only for a person
/// with words. Without it, or when it fails, Parakeet writes the text as before.
enum ParakeetVocabulary {
    /// "About 103 MB": encoder, mel spectrogram, vocab and tokenizer of FluidInference/parakeet-ctc-110m-coreml.
    static let downloadBytes: Int64 = 103_000_000
    /// FluidAudio tunes its rescorer for vocabularies of several hundred terms; the cap is Diduny Cloud's.
    static let termsLimit = SpeechUserContext.termsLimit

    static var directory: URL { CtcModels.defaultCacheDirectory(for: .ctc110m) }
    static var isDownloaded: Bool { CtcModels.modelsExist(at: directory) }

    static func terms(settings: SettingsStorage = .shared) -> [String] {
        Array(SpeechUserContext.vocabularyTerms(settings: settings).prefix(termsLimit))
    }

    /// A Parakeet model's size in Local models: with the vocabulary model when the person has words.
    static func parakeetDownloadBytes(hasWords: Bool, parakeetBytes: Int64 = ParakeetProvider.downloadBytes) -> Int64 {
        parakeetBytes + (hasWords ? downloadBytes : 0)
    }

    static func download(progress: @escaping @Sendable (Double) -> Void) async throws {
        guard !isDownloaded else { return }
        try await ModelHub.download(
            .parakeetCtc110m, to: directory.deletingLastPathComponent(),
            progressHandler: { progress($0.fractionCompleted) }
        )
    }

    /// Parakeet, then the vocabulary model for a person with words, as one progress bar.
    /// A failed vocabulary model leaves Parakeet downloaded: transcripts then go without boosting.
    static func downloadWithParakeet(
        terms: [String],
        progress: @escaping @Sendable (Double) -> Void,
        parakeetBytes: Int64 = ParakeetProvider.downloadBytes,
        parakeet: (@escaping @Sendable (Double) -> Void) async throws -> Void,
        vocabularyModel: (@escaping @Sendable (Double) -> Void) async throws -> Void
    ) async throws {
        guard !terms.isEmpty else { return try await parakeet(progress) }
        let share = Double(parakeetBytes) / Double(parakeetDownloadBytes(hasWords: true, parakeetBytes: parakeetBytes))
        try await parakeet { progress($0 * share) }
        do {
            try await vocabularyModel { progress(share + $0 * (1 - share)) }
        } catch {
            Log.transcription.warning("Parakeet vocabulary model not downloaded: \((error as NSError).domain, privacy: .public) \((error as NSError).code, privacy: .public)")
        }
    }

    /// The text with the person's words boosted. The plain text when there are no words, when the model is
    /// missing (it then downloads for the next transcript) and when boosting fails (`rescore` gives nil).
    static func boosted(
        _ text: String,
        terms: [String],
        isModelDownloaded: Bool,
        fetchModel: () -> Void,
        rescore: ([String]) async -> String?
    ) async -> String {
        guard !terms.isEmpty else { return text }
        guard isModelDownloaded else {
            fetchModel()
            return text
        }
        return await rescore(terms) ?? text
    }
}
