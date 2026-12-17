import AVFoundation
import FluidAudio
import Foundation
import Speech

enum BenchmarkEngineKind: String, Codable {
    case cloud, local, onDevice
}

enum BenchmarkAvailability: Equatable {
    case ready
    case notDownloaded
    case noKey
    case signedOut
    case appleSiliconOnly
    case notOnThisMac
}

struct BenchmarkOutput: Sendable {
    let text: String
    let seconds: TimeInterval
    /// Model load time, reported apart from transcription time (0 when warm or remote).
    let loadSeconds: TimeInterval
    /// Language the engine heard, when it reports one (Diduny does, per token).
    var detectedLanguage: String? = nil
}

/// One engine the Benchmark tab can run on a recording's audio file.
protocol BenchmarkEngine: Sendable {
    var id: String { get }
    var name: String { get }
    var kind: BenchmarkEngineKind { get }
    /// Matches a provider selection when this engine can be made the dictation default.
    var defaultSelection: JobProviderSelection? { get }
    @MainActor func availability() -> BenchmarkAvailability
    func transcribe(_ url: URL, language: String) async throws -> BenchmarkOutput
}

private func timed<T>(_ body: () async throws -> T) async rethrows -> (T, TimeInterval) {
    let start = Date()
    let value = try await body()
    return (value, Date().timeIntervalSince(start))
}

// MARK: - Diduny (cloud)

struct DidunyBenchmarkEngine: BenchmarkEngine {
    let id = "diduny"
    let name = "Diduny"
    let kind = BenchmarkEngineKind.cloud
    var defaultSelection: JobProviderSelection? { .didunyCloud }

    @MainActor func availability() -> BenchmarkAvailability {
        AuthService.shared.isLoggedIn ? .ready : .signedOut
    }

    /// The realtime service per clip (a fake in tests).
    var makeService: @Sendable () -> RealtimeTranscriptionProtocol = { CloudRealtimeService() }

    /// Replays the clip over the realtime socket exactly like live dictation:
    /// 100ms PCM chunks at real-time pace, then Stop. `seconds` is Stop → final
    /// text, the wait the user feels; the text is raw tokens before server cleanup.
    func transcribe(_ url: URL, language: String) async throws -> BenchmarkOutput {
        let samples = try AudioConverter.samples(from: url)
        let service = makeService()
        let collector = TokenCollector()
        service.onTokensReceived = { collector.add($0) }
        let text: String
        let seconds: TimeInterval
        do {
            try await service.connect(languageHints: language == BenchmarkRun.autoLanguage ? [] : [language], enableSpeakerDiarization: false)
            let chunk = 1600 // 100ms at 16kHz
            var index = 0
            let clock = ContinuousClock()
            let start = clock.now
            while index < samples.count {
                try Task.checkCancellation()
                // Real-time pacing against the clock, so the tail is still in flight at Stop like live dictation.
                try await clock.sleep(until: start + .milliseconds(100 * (index / chunk)))
                let end = min(index + chunk, samples.count)
                service.sendAudioData(Self.pcm16(samples[index ..< end]))
                index = end
            }
            let timed = await timedAsync { await service.finalize(profile: .dictationFast) }
            seconds = timed.1
            text = collector.text
        } catch {
            // NET-4d: a cancelled or failed clip leaves no socket or ping loop behind.
            await service.disconnect()
            throw error
        }
        await service.disconnect()
        guard !text.isEmpty else { throw TranscriptionError.emptyTranscription }
        return BenchmarkOutput(text: text, seconds: seconds, loadSeconds: 0, detectedLanguage: collector.language)
    }

    /// Tokens arrive on the socket's queue; keep them in order without hopping tasks.
    private final class TokenCollector: @unchecked Sendable {
        private let lock = NSLock()
        private var final = "", provisional = ""
        private var languageCounts: [String: Int] = [:]
        func add(_ tokens: [RealtimeToken]) {
            lock.lock(); defer { lock.unlock() }
            var latest = ""
            for token in tokens where !token.text.isEmpty {
                if token.isFinal {
                    final += token.text
                    if let language = token.language { languageCounts[language, default: 0] += token.text.count }
                } else { latest += token.text }
            }
            provisional = latest
        }
        var text: String {
            lock.lock(); defer { lock.unlock() }
            return (final + provisional).trimmingCharacters(in: .whitespacesAndNewlines)
        }
        /// The language most of the final text was in.
        var language: String? {
            lock.lock(); defer { lock.unlock() }
            return languageCounts.max { $0.value < $1.value }?.key
        }
    }

    private static func pcm16(_ samples: ArraySlice<Float>) -> Data {
        var data = Data(capacity: samples.count * 2)
        for sample in samples {
            var value = Int16(max(-1, min(1, sample)) * Float(Int16.max)).littleEndian
            withUnsafeBytes(of: &value) { data.append(contentsOf: $0) }
        }
        return data
    }

    private func timedAsync<T>(_ work: () async -> T) async -> (T, TimeInterval) {
        let start = Date()
        let value = await work()
        return (value, Date().timeIntervalSince(start))
    }
}

// MARK: - ElevenLabs (bring your own key)

struct ElevenLabsBenchmarkEngine: BenchmarkEngine {
    let id = "elevenlabs"
    let name = "ElevenLabs Scribe"
    let kind = BenchmarkEngineKind.cloud
    var defaultSelection: JobProviderSelection? { JobProviderSelection(providerID: STTProviderID.elevenLabs, modelID: nil) }

    @MainActor func availability() -> BenchmarkAvailability {
        ProviderKeyStore.shared.key(for: STTProviderID.elevenLabs) == nil ? .noKey : .ready
    }

    func transcribe(_ url: URL, language: String) async throws -> BenchmarkOutput {
        let (result, seconds) = try await timed { try await ElevenLabsBatchService().transcribe(audioURL: url, languageCode: language) }
        // Same promise as dictation: ask ElevenLabs to delete the file transcript.
        if let id = result.transcriptionID {
            Task {
                await RemoteDeletionQueue.shared.enqueue(providerID: STTProviderID.elevenLabs, remoteID: id)
                await RemoteDeletionQueue.shared.process()
            }
        }
        return BenchmarkOutput(text: result.transcript.text, seconds: seconds, loadSeconds: 0)
    }
}

// MARK: - Whisper (local, one engine per downloaded model)

struct WhisperBenchmarkEngine: BenchmarkEngine {
    let model: WhisperModelManager.WhisperModel
    var id: String { "whisper-\(model.name)" }
    var name: String { "Whisper \(model.displayName)" }
    let kind = BenchmarkEngineKind.local
    var defaultSelection: JobProviderSelection? {
        SettingsStorage.shared.selectedWhisperModel == model.name
            ? JobProviderSelection(providerID: STTProviderID.localWhisper, modelID: nil) : nil
    }

    @MainActor func availability() -> BenchmarkAvailability {
        WhisperModelManager.shared.isModelDownloaded(model) ? .ready : .notDownloaded
    }

    func transcribe(_ url: URL, language: String) async throws -> BenchmarkOutput {
        let samples = try AudioConverter.samples(from: url)
        let path = WhisperModelManager.shared.modelPath(for: model)
        let (context, load) = try await timed { try WhisperContext(modelPath: path) }
        let (transcript, seconds) = try await timed { try await context.transcribe(samples: samples, language: language) }
        return BenchmarkOutput(text: transcript.text.trimmingCharacters(in: .whitespacesAndNewlines), seconds: seconds, loadSeconds: load)
    }
}

// MARK: - Parakeet (local, Neural Engine via FluidAudio)

actor ParakeetModelStore {
    static let shared = ParakeetModelStore()
    /// Frees the model after the "Unload local models after" interval and on memory pressure (MOD-1).
    static let unloader = IdleModelUnloader(name: "parakeet") { await ParakeetModelStore.shared.unloadIfIdle() }
    static var isSupportedHardware: Bool {
        #if arch(arm64)
            true
        #else
            false
        #endif
    }

    /// The selected Parakeet model's folder and download state.
    static var directory: URL { ParakeetModel.selected.directory }
    static var isDownloaded: Bool { ParakeetModel.selected.isDownloaded }

    /// One model in memory at a time: loading another one unloads it.
    private var loadedModel: (model: ParakeetModel, manager: AsrManager)?
    private var ctcModels: CtcModels?
    private var boosting: (terms: [String], session: VocabularyBoostingSession)?
    private var vocabularyFetch: Task<Void, Never>?

    /// Loads (downloading on first use) and returns the manager plus the time it took.
    func loaded(_ model: ParakeetModel = .selected, progress: ((Double) -> Void)? = nil) async throws -> (AsrManager, TimeInterval) {
        if let loadedModel, loadedModel.model == model { return (loadedModel.manager, 0) }
        unload(keeping: model)
        let start = Date()
        let models = try await AsrModels.downloadAndLoad(version: model.version, progressHandler: progress.map { handler in
            { handler($0.fractionCompleted) }
        })
        let manager = AsrManager(config: .default)
        try await manager.loadModels(models)
        loadedModel = (model, manager)
        Log.transcription.info("Parakeet model loaded: \(model.engineID, privacy: .public)")
        // A load outside a use (preload) starts the idle timer; inside a use, the use's end does.
        Self.unloader.modelLoaded()
        return (manager, Date().timeIntervalSince(start))
    }

    /// Frees the model and the vocabulary rescoring models when nothing uses them (idle timer, memory pressure).
    func unloadIfIdle() async {
        guard Self.unloader.isIdle, let loaded = loadedModel else { return }
        // Cleared before the await: a request during cleanup loads a fresh manager.
        loadedModel = nil
        ctcModels = nil
        boosting = nil
        await loaded.manager.cleanup()
        Log.transcription.info("Parakeet model unloaded after inactivity: \(loaded.model.engineID, privacy: .public)")
    }

    var isLoadedForTesting: Bool { loadedModel != nil }

    /// Frees the model in memory unless it is `model` (the selection changed).
    func unload(keeping model: ParakeetModel) {
        guard let loadedModel, loadedModel.model != model else { return }
        self.loadedModel = nil
        Log.transcription.info("Parakeet model unloaded: \(loadedModel.model.engineID, privacy: .public)")
    }

    func delete(_ model: ParakeetModel = .selected) throws {
        if loadedModel?.model == model { loadedModel = nil }
        // The vocabulary model serves every Parakeet model: it goes with the last one.
        if !ParakeetModel.keepsVocabularyModel(afterDeleting: model, isDownloaded: { $0.isDownloaded }) {
            ctcModels = nil
            boosting = nil
            try? FileManager.default.removeItem(at: ParakeetVocabulary.directory)
        }
        try FileManager.default.removeItem(at: model.directory)
    }

    /// `ParakeetVocabulary.boosted` with FluidAudio's CTC rescoring; never throws.
    func boostedText(_ result: ASRResult, samples: [Float], terms: [String]) async -> String {
        let text = await ParakeetVocabulary.boosted(
            result.text, terms: terms, isModelDownloaded: ParakeetVocabulary.isDownloaded,
            fetchModel: fetchVocabularyModel,
            rescore: { terms in
                do {
                    let session = try await boostingSession(terms)
                    return await session.rescore(text: result.text, tokenTimings: result.tokenTimings ?? [], audioSamples: samples)?.text
                } catch {
                    Log.transcription.warning("Parakeet vocabulary off: \((error as NSError).domain, privacy: .public) \((error as NSError).code, privacy: .public)")
                    return nil
                }
            }
        )
        Log.transcription.info("Parakeet vocabulary: terms=\(terms.count, privacy: .public) changed=\(text != result.text, privacy: .public)")
        return text
    }

    private func boostingSession(_ terms: [String]) async throws -> VocabularyBoostingSession {
        if let boosting, boosting.terms == terms { return boosting.session }
        let models: CtcModels
        if let ctcModels { models = ctcModels } else {
            models = try await CtcModels.load(from: ParakeetVocabulary.directory)
            ctcModels = models
        }
        let vocabulary = CustomVocabularyContext(terms: terms.map { CustomVocabularyTerm(text: $0) })
        let session = try await VocabularyBoostingSession(vocabulary: vocabulary, ctcModels: models)
        boosting = (terms, session)
        return session
    }

    /// A person who added words after Parakeet: the vocabulary model downloads in the background for the next transcript.
    private func fetchVocabularyModel() {
        guard vocabularyFetch == nil else { return }
        vocabularyFetch = Task {
            do { try await ParakeetVocabulary.download { _ in } } catch {
                Log.transcription.warning("Parakeet vocabulary model not downloaded: \((error as NSError).domain, privacy: .public) \((error as NSError).code, privacy: .public)")
            }
            self.vocabularyFetchEnded()
        }
    }

    private func vocabularyFetchEnded() {
        vocabularyFetch = nil
    }
}

/// One Parakeet model; the default is the selected one (the Parakeet engine of the modes).
struct ParakeetBenchmarkEngine: BenchmarkEngine {
    var model: ParakeetModel = .selected
    var id: String { model.engineID }
    var name: String { model.displayName }
    let kind = BenchmarkEngineKind.local
    let defaultSelection: JobProviderSelection? = nil

    @MainActor func availability() -> BenchmarkAvailability {
        guard ParakeetModelStore.isSupportedHardware else { return .appleSiliconOnly }
        guard model.isSupported() else { return .notOnThisMac }
        return model.isDownloaded ? .ready : .notDownloaded
    }

    func transcribe(_ url: URL, language: String) async throws -> BenchmarkOutput {
        // In use from the load to the last rescoring: the idle timer and memory pressure never free it meanwhile.
        ParakeetModelStore.unloader.beginUse()
        defer { ParakeetModelStore.unloader.endUse() }
        let samples = try AudioConverter.samples(from: url)
        let (manager, load) = try await ParakeetModelStore.shared.loaded(model)
        let hint = Language(rawValue: language)
        var state = TdtDecoderState.make()
        let terms = ParakeetVocabulary.terms()
        let (text, seconds) = try await timed {
            let result = try await manager.transcribe(samples, decoderState: &state, language: hint)
            return await ParakeetModelStore.shared.boostedText(result, samples: samples, terms: terms)
        }
        return BenchmarkOutput(text: text, seconds: seconds, loadSeconds: load)
    }
}

// MARK: - Apple (on-device)

struct AppleBenchmarkEngine: BenchmarkEngine {
    let id = "apple"
    let name = "Apple"
    let kind = BenchmarkEngineKind.onDevice
    let defaultSelection: JobProviderSelection? = nil

    @MainActor func availability() -> BenchmarkAvailability {
        // One recognizer per language until the readiness cache is dropped (MEET-2).
        SpeechRecognizerCache.supportsOnDevice(BenchmarkRunner.defaultLanguage) ? .ready : .notOnThisMac
    }

    /// macOS 26+: SpeechAnalyzer's DictationTranscriber (its newer SpeechTranscriber has no Ukrainian).
    /// Older macOS: on-device SFSpeechRecognizer.
    func transcribe(_ url: URL, language: String) async throws -> BenchmarkOutput {
        // Apple can't detect the language; in Auto it gets what Diduny heard (see the runner).
        let locale = Locale(identifier: language == BenchmarkRun.autoLanguage ? BenchmarkRunner.defaultLanguage : language)
        let terms = AppleLiveTranscriptionService.contextualStrings()
        if #available(macOS 26, *) {
            let (text, seconds) = try await timed { try await Self.transcribeWithAnalyzer(url, locale: locale, terms: terms) }
            return BenchmarkOutput(text: text, seconds: seconds, loadSeconds: 0)
        }
        let (text, seconds) = try await timed { try await Self.transcribeWithRecognizer(url, locale: locale, terms: terms) }
        return BenchmarkOutput(text: text, seconds: seconds, loadSeconds: 0)
    }

    @available(macOS 26, *)
    private static func transcribeWithAnalyzer(_ url: URL, locale: Locale, terms: [String]) async throws -> String {
        guard let supported = await DictationTranscriber.supportedLocale(equivalentTo: locale) else {
            throw TranscriptionError.apiError(String(localized: "Apple speech recognition doesn't support this language."))
        }
        let transcriber = DictationTranscriber(locale: supported, preset: .longDictation)
        if let request = try await AssetInventory.assetInstallationRequest(supporting: [transcriber]) {
            try await request.downloadAndInstall()
        }
        let analyzer = SpeechAnalyzer(modules: [transcriber])
        await analyzer.setVocabulary(terms)
        let collector = Task {
            var parts: [String] = []
            for try await result in transcriber.results {
                parts.append(String(result.text.characters).trimmingCharacters(in: .whitespaces))
            }
            return parts.filter { !$0.isEmpty }.joined(separator: " ")
        }
        try await analyzer.start(inputAudioFile: AVAudioFile(forReading: url), finishAfterFile: true)
        let text = try await collector.value
        guard !text.isEmpty else { throw TranscriptionError.emptyTranscription }
        return text
    }

    private static func transcribeWithRecognizer(_ url: URL, locale: Locale, terms: [String]) async throws -> String {
        if SFSpeechRecognizer.authorizationStatus() == .notDetermined {
            _ = await withCheckedContinuation { cont in SFSpeechRecognizer.requestAuthorization { cont.resume(returning: $0) } }
        }
        guard SFSpeechRecognizer.authorizationStatus() == .authorized,
              let recognizer = SFSpeechRecognizer(locale: locale)
        else { throw TranscriptionError.apiError(String(localized: "Allow Speech Recognition for Diduny in System Settings › Privacy & Security.")) }
        let request = SFSpeechURLRecognitionRequest(url: url)
        request.requiresOnDeviceRecognition = true
        request.addsPunctuation = true
        request.contextualStrings = terms
        return try await withCheckedThrowingContinuation { (cont: CheckedContinuation<String, Error>) in
            var done = false
            recognizer.recognitionTask(with: request) { result, error in
                guard !done else { return }
                if let result, result.isFinal {
                    done = true
                    cont.resume(returning: result.bestTranscription.formattedString)
                } else if let error {
                    done = true
                    cont.resume(throwing: error)
                }
            }
        }
    }
}

enum BenchmarkEngineCatalog {
    /// Every engine, ready or not. Parakeet is omitted on Intel (spec AC), a Parakeet model this macOS can't run too.
    static func all() -> [any BenchmarkEngine] {
        var engines: [any BenchmarkEngine] = [DidunyBenchmarkEngine(), ElevenLabsBenchmarkEngine()]
        engines += parakeetEngines()
        engines += WhisperModelManager.availableModels.map { WhisperBenchmarkEngine(model: $0) }
        engines.append(AppleBenchmarkEngine())
        return engines
    }

    /// One engine per Parakeet model this Mac can run.
    static func parakeetEngines(isSupported: (ParakeetModel) -> Bool = { $0.isSupported() }) -> [ParakeetBenchmarkEngine] {
        ParakeetModel.allCases.filter(isSupported).map { ParakeetBenchmarkEngine(model: $0) }
    }
}

/// On-device engines usable as a mode's engine (the selected Parakeet model, Apple).
enum OnDeviceEngines {
    static func make(id: String?) -> (any BenchmarkEngine)? {
        switch id {
        case STTProviderID.parakeet: ParakeetBenchmarkEngine()
        case STTProviderID.appleSpeech: AppleBenchmarkEngine()
        default: nil
        }
    }

    /// The engine when it is ready on this Mac, else nil.
    @MainActor static func engine(id: String?) -> (any BenchmarkEngine)? {
        guard let engine = make(id: id), engine.availability() == .ready else { return nil }
        return engine
    }

    static let notReadyMessage = String(localized: "The selected on-device engine isn't ready on this Mac. Download it in Local Models or pick another engine in Settings › Modes.")
}
