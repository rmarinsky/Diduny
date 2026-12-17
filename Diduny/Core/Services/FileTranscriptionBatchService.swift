import AppKit
import Foundation
import Observation

private actor AsyncPermitPool {
    private struct Waiter {
        let id: UUID
        let continuation: CheckedContinuation<Void, Error>
    }

    private var availablePermits: Int
    private var waiters: [Waiter] = []

    init(limit: Int) {
        availablePermits = limit
    }

    func acquire() async throws {
        try Task.checkCancellation()
        if availablePermits > 0 {
            availablePermits -= 1
            return
        }

        let waiterID = UUID()
        try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation {
                (continuation: CheckedContinuation<Void, Error>) in
                guard !Task.isCancelled else {
                    continuation.resume(throwing: CancellationError())
                    return
                }
                waiters.append(Waiter(id: waiterID, continuation: continuation))
            }
        } onCancel: {
            Task { await self.cancel(waiterID: waiterID) }
        }
    }

    func release() {
        if waiters.isEmpty {
            availablePermits += 1
        } else {
            waiters.removeFirst().continuation.resume()
        }
    }

    private func cancel(waiterID: UUID) {
        guard let index = waiters.firstIndex(where: { $0.id == waiterID }) else { return }
        waiters.remove(at: index).continuation.resume(throwing: CancellationError())
    }
}

private enum RemotePreflightOutcome {
    case metadata(UUID, RemoteMediaMetadata)
    case authorizationRequired(UUID, RemoteMediaExtractorError)
    case failed(UUID, String)
}

struct FileTranscriptionSettingsSnapshot {
    let provider: TranscriptionProvider
    let languageHints: [String]
    let localModelName: String
    /// Parakeet / Apple picked for files; transcribes on this Mac instead of Whisper.
    var onDeviceEngineID: String? = nil
    /// Nothing on this Mac can run the Files engine; the batch refuses with this message (plan default 16).
    var unavailableMessage: String? = nil

    /// "<engine>" or "<engine>:<model>", the label other analytics events send.
    var engineLabel: String {
        onDeviceEngineID ?? (provider == .cloud ? EngineID.didunyCloud.rawValue
            : EngineID.whisper.rawValue + ":" + localModelName)
    }

    static let nothingReadyMessage = String(localized: "No on-device engine is ready for files. Download Parakeet V3 or a Whisper model in Settings › Local models.")

    @MainActor
    static func current() -> Self {
        let settings = SettingsStorage.shared
        let whisper = WhisperModelManager.shared
        return resolve(
            defaults: settings.modeDefaults,
            readiness: EngineReadinessCache.shared,
            whisper: .init(downloaded: whisper.downloadedModels, selected: whisper.selectedModel()?.name),
            languageHints: settings.speechLanguageHints,
            selectedWhisperModel: settings.selectedWhisperModel
        )
    }

    /// Files and URLs run on this Mac only (decision 3): the Files engine (default Parakeet V3) with its
    /// fallback; a stored cloud engine runs Whisper. Audio never leaves the Mac.
    @MainActor
    static func resolve(
        defaults: ModeDefaults,
        readiness: any EngineReadinessSource,
        whisper: EffectiveEngineResolver.WhisperState,
        languageHints: [String],
        selectedWhisperModel: String
    ) -> Self {
        let stored = defaults.selection(for: .file)
        let onThisMac: Set<EngineID> = [.whisper, .parakeet, .appleSpeech]
        let override = EngineID(rawValue: stored.providerID).map(onThisMac.contains) == true
            ? nil : JobProviderSelection(providerID: EngineID.whisper.rawValue, modelID: nil)
        var snapshot = Self(provider: .local, languageHints: languageHints, localModelName: selectedWhisperModel)
        switch EffectiveEngineResolver.resolve(job: .file, override: override, defaults: defaults,
                                               readiness: readiness, whisper: whisper) {
        case let .engine(engine, model), let .fallback(engine, model, _):
            if STTProviderID.onDeviceEngines.contains(engine.rawValue) {
                snapshot.onDeviceEngineID = engine.rawValue
            } else if let model {
                snapshot = Self(provider: .local, languageHints: languageHints, localModelName: model)
            }
        case .none:
            snapshot.unavailableMessage = nothingReadyMessage
        }
        return snapshot
    }

    /// An engine the batch window offers. It lists only what can run on this Mac now.
    enum EngineOption: Hashable {
        case parakeet
        /// A downloaded Whisper model, by file name such as `ggml-large-v3-turbo`.
        case whisper(String)
        case appleSpeech
    }

    /// Parakeet, then the downloaded Whisper models in catalog order, then Apple Speech.
    static func availableOptions(parakeetReady: Bool, downloadedWhisper: Set<String>, appleSpeechReady: Bool)
        -> [EngineOption]
    {
        var options: [EngineOption] = parakeetReady ? [.parakeet] : []
        options += WhisperModelManager.availableModels
            .filter { downloadedWhisper.contains($0.name) }
            .map { .whisper($0.name) }
        if appleSpeechReady { options.append(.appleSpeech) }
        return options
    }

    /// The option that matches the Files engine in Settings › Modes, else the first one.
    static func defaultOption(for current: Self, in options: [EngineOption]) -> EngineOption? {
        let preferred: EngineOption = switch current.onDeviceEngineID {
        case STTProviderID.parakeet?: .parakeet
        case STTProviderID.appleSpeech?: .appleSpeech
        default: .whisper(current.localModelName)
        }
        return options.contains(preferred) ? preferred : options.first
    }

    static func snapshot(for option: EngineOption, languageHints: [String]) -> Self {
        switch option {
        case .parakeet:
            Self(provider: .local, languageHints: languageHints, localModelName: "", onDeviceEngineID: STTProviderID.parakeet)
        case let .whisper(model):
            Self(provider: .local, languageHints: languageHints, localModelName: model)
        case .appleSpeech:
            Self(provider: .local, languageHints: languageHints, localModelName: "", onDeviceEngineID: STTProviderID.appleSpeech)
        }
    }
}

struct ImportedMediaIdentity: Codable, Equatable {
    let fileName: String
    let fileSizeBytes: Int64?

    init(sourceURL: URL) {
        fileName = sourceURL.lastPathComponent
        let size = try? sourceURL.resourceValues(forKeys: [.fileSizeKey]).fileSize
        fileSizeBytes = size.flatMap(Int64.init)
    }
}

struct BatchTranscriptionItem: Codable, Identifiable, Equatable {
    enum RemoteArtifactWork: Codable, Equatable {
        case all
        case captionsOnly
        case transcriptOnly
    }

    enum Status: Codable, Equatable {
        case queued
        case checkingLink
        case checkingDuplicate
        case retrievingCaptions
        case downloading
        case preparing
        case uploading
        case processing
        case finalizing
        case completed
        case partialResult
        case duplicate
        case authorizationPaused
        case failed
        case cancelled

        var isTerminal: Bool {
            switch self {
            case .completed, .partialResult, .duplicate, .failed, .cancelled:
                true
            default:
                false
            }
        }

        var showsInBatchInspector: Bool {
            self != .completed && self != .duplicate
        }
    }

    let id: UUID
    let sourceURL: URL
    let sourceIdentity: ImportedMediaIdentity
    let remoteSource: YouTubeRemoteMediaSource?
    var remoteMetadata: RemoteMediaMetadata?
    var durationSeconds: TimeInterval?
    var status: Status
    var transcriptionText: String?
    var recordingID: UUID?
    var errorMessage: String?
    var progressFraction: Double?
    var downloadedBytes: Int64?
    var totalDownloadBytes: Int64?
    var sourceCaptionArtifacts: [TranscriptArtifact] = []
    var captionErrorMessage: String?
    var remoteArtifactWork: RemoteArtifactWork = .all
    var downloadedAudioURL: URL?
    var cloudJobID: String?
    /// Selection used by the persisted job; nil denotes the full source.
    var cloudJobTrimRange: AudioTrimRange?
    var startedAt: Date?
    var finishedAt: Date?

    init(id: UUID = UUID(), sourceURL: URL) {
        self.id = id
        self.sourceURL = sourceURL
        sourceIdentity = ImportedMediaIdentity(sourceURL: sourceURL)
        remoteSource = nil
        status = .queued
    }

    init(id: UUID = UUID(), remoteSource: YouTubeRemoteMediaSource) {
        self.id = id
        sourceURL = remoteSource.canonicalURL
        sourceIdentity = ImportedMediaIdentity(sourceURL: remoteSource.canonicalURL)
        self.remoteSource = remoteSource
        status = .queued
    }

    var displayName: String {
        remoteMetadata?.source.title
            ?? (remoteSource == nil ? sourceURL.lastPathComponent : sourceURL.absoluteString)
    }
}

/// What a resume after a crash reads from a batch item (MOD-4). A change here is written to disk at once;
/// any other change of status may wait up to 0.5 s.
struct BatchCheckpointKey: Equatable {
    let recordingID: UUID?
    let downloadedAudioURL: URL?
    let cloudJobID: String?
    let cloudJobTrimRange: AudioTrimRange?
    let sourceCaptionArtifacts: [TranscriptArtifact]
    let transcriptionText: String?
    let remoteMetadata: RemoteMediaMetadata?
    /// The status itself when it is terminal or paused for authorization; nil for every intermediate status.
    let durableStatus: BatchTranscriptionItem.Status?

    init(_ item: BatchTranscriptionItem) {
        recordingID = item.recordingID
        downloadedAudioURL = item.downloadedAudioURL
        cloudJobID = item.cloudJobID
        cloudJobTrimRange = item.cloudJobTrimRange
        sourceCaptionArtifacts = item.sourceCaptionArtifacts
        transcriptionText = item.transcriptionText // perf-rule: transcript-access ok — batch item checkpoint field, not a library read
        remoteMetadata = item.remoteMetadata
        durableStatus = item.status.isTerminal || item.status == .authorizationPaused ? item.status : nil
    }
}

struct BatchTranscriptionDuplicate: Equatable {
    let recordingID: UUID
    let transcriptionText: String?
    let durationSeconds: TimeInterval
    let sourceCaptionArtifacts: [TranscriptArtifact]

    init(
        recordingID: UUID,
        transcriptionText: String?,
        durationSeconds: TimeInterval,
        sourceCaptionArtifacts: [TranscriptArtifact] = []
    ) {
        self.recordingID = recordingID
        self.transcriptionText = transcriptionText
        self.durationSeconds = durationSeconds
        self.sourceCaptionArtifacts = sourceCaptionArtifacts
    }
}

@MainActor
protocol FileTranscriptionBatchPreparing: AnyObject {
    func prepare(sourceURL: URL) async throws -> ImportedMediaAudioPreparer.PreparedAudio
}

extension ImportedMediaAudioPreparer: FileTranscriptionBatchPreparing {}

@MainActor
protocol FileTranscriptionBatchTranscribing: AnyObject {
    func preflightError(for settings: FileTranscriptionSettingsSnapshot) -> String?
    func transcribe(
        audioFileURL: URL,
        settings: FileTranscriptionSettingsSnapshot,
        source: String,
        sourceDurationSeconds: TimeInterval?,
        resumeJobID: String?,
        onJobSubmitted: @escaping (String) -> Void,
        onUpdate: @escaping (JobProgressUpdate) -> Void
    ) async throws -> GeneratedTranscript
}

@MainActor
protocol FileTranscriptionBatchRecordingStoring: AnyObject {
    func completedDuplicate(sourceIdentity: ImportedMediaIdentity) -> BatchTranscriptionDuplicate?
    func completedDuplicate(remoteProvider: String, mediaID: String) -> BatchTranscriptionDuplicate?
    func completedDuplicate(remoteMetadata: RemoteMediaSourceMetadata, durationSeconds: TimeInterval)
        -> BatchTranscriptionDuplicate?
    func savePreparedAudio(
        at audioURL: URL,
        durationSeconds: TimeInterval,
        sourceIdentity: ImportedMediaIdentity
    ) -> UUID?
    func savePreparedAudio(
        at audioURL: URL,
        durationSeconds: TimeInterval,
        remoteMetadata: RemoteMediaSourceMetadata,
        sourceCaptionArtifacts: [TranscriptArtifact]
    ) -> UUID?
    func audioFileURL(recordingID: UUID) -> URL?
    func storedRecording(recordingID: UUID) -> Recording?
    func markProcessing(recordingID: UUID)
    func markCompleted(
        recordingID: UUID,
        transcript: GeneratedTranscript,
        provenance: GeneratedTranscriptProvenance?,
        engine: String?
    )
    func markFailed(recordingID: UUID, error: String)
    func markUnprocessed(recordingID: UUID)
    func updateSourceCaptionArtifacts(recordingID: UUID, artifacts: [TranscriptArtifact])
}

extension FileTranscriptionBatchRecordingStoring {
    func storedRecording(recordingID _: UUID) -> Recording? {
        nil
    }

    func completedDuplicate(remoteProvider _: String, mediaID _: String) -> BatchTranscriptionDuplicate? {
        nil
    }

    func completedDuplicate(
        remoteMetadata _: RemoteMediaSourceMetadata,
        durationSeconds _: TimeInterval
    ) -> BatchTranscriptionDuplicate? {
        nil
    }

    func updateSourceCaptionArtifacts(recordingID _: UUID, artifacts _: [TranscriptArtifact]) {}

    func savePreparedAudio(
        at audioURL: URL,
        durationSeconds: TimeInterval,
        remoteMetadata: RemoteMediaSourceMetadata,
        sourceCaptionArtifacts _: [TranscriptArtifact]
    ) -> UUID? {
        savePreparedAudio(
            at: audioURL,
            durationSeconds: durationSeconds,
            sourceIdentity: ImportedMediaIdentity(sourceURL: remoteMetadata.canonicalURL)
        )
    }
}

@MainActor
protocol FileTranscriptionBatchPersisting: AnyObject {
    func createBatch(name: String, description: String, recordingIDs: [UUID]) throws -> UUID
    func addRecordingIDs(_ recordingIDs: [UUID], to batchID: UUID) throws
    func replaceRecordingIDs(_ recordingIDs: [UUID], in batchID: UUID) throws
    func replaceWorkItems(_ items: [BatchTranscriptionItem], in batchID: UUID, durability: BatchWriteDurability) throws
    func reopenBatch(_ batchID: UUID) throws
    func closeBatch(_ batchID: UUID) throws
}

extension FileTranscriptionBatchPersisting {
    func replaceWorkItems(_ items: [BatchTranscriptionItem], in batchID: UUID) throws {
        try replaceWorkItems(items, in: batchID, durability: .checkpoint)
    }
}

extension TranscriptionBatchStorage: FileTranscriptionBatchPersisting {
    func createBatch(name: String, description: String, recordingIDs: [UUID]) throws -> UUID {
        try create(
            name: name,
            description: description,
            recordingIDs: recordingIDs
        ).id
    }

    func closeBatch(_ batchID: UUID) throws {
        try close(batchID: batchID)
    }

    func reopenBatch(_ batchID: UUID) throws {
        try reopen(batchID: batchID)
    }
}

@Observable
@MainActor
final class FileTranscriptionBatchService {
    static let cloudConcurrencyLimit = 3

    static let shared = FileTranscriptionBatchService(
        preparer: ImportedMediaAudioPreparer(),
        transcriber: LiveFileTranscriptionBatchTranscriber(),
        recordingStore: LiveFileTranscriptionBatchRecordingStore(),
        remoteExtractor: BundledRemoteMediaExtractor(),
        chromeProfile: {
            BrowserSessionStore.selected(
                from: BrowserSessionStore.discover(),
                selectionID: SettingsStorage.shared.selectedBrowserSessionID,
                legacyChromeProfileID: SettingsStorage.shared.selectedChromeProfileID
            )
        },
        remoteMediaAuthorized: {
            SettingsStorage.shared.remoteMediaRightsAcknowledged
        },
        batchPersistence: TranscriptionBatchStorage.shared,
        // A batch decides on fresh readiness (MEET-2).
        settingsSnapshot: { EngineReadinessCache.shared.invalidate(); return .current() },
        playCompletionSound: {
            guard SettingsStorage.shared.playSoundOnCompletion else { return }
            CompletionSound.play()
        }
    )

    private(set) var items: [BatchTranscriptionItem] = []
    private(set) var isProcessing = false
    private(set) var activeItemIDs: Set<UUID> = []
    private(set) var batchError: String?

    var finishedCount: Int {
        items.count(where: { $0.status.isTerminal })
    }

    var completedCount: Int {
        items.count(where: { $0.status == .completed || $0.status == .duplicate })
    }

    var duplicateCount: Int {
        items.count(where: { $0.status == .duplicate })
    }

    var failedCount: Int {
        items.count(where: { $0.status == .failed })
    }

    var progress: Double {
        guard !items.isEmpty else { return 0 }
        return Double(finishedCount) / Double(items.count)
    }

    var activeBatchID: UUID? {
        currentBatchID
    }

    func isActive(_ itemID: UUID) -> Bool {
        activeItemIDs.contains(itemID)
    }

    private let preparer: FileTranscriptionBatchPreparing
    private let transcriber: FileTranscriptionBatchTranscribing
    private let recordingStore: FileTranscriptionBatchRecordingStoring
    private let batchPersistence: FileTranscriptionBatchPersisting?
    private let remoteExtractor: RemoteMediaExtracting?
    private let chromeProfile: @MainActor () -> ChromeProfile?
    private let remoteMediaAuthorized: @MainActor () -> Bool
    private let settingsSnapshot: @MainActor () -> FileTranscriptionSettingsSnapshot
    private let playCompletionSound: @MainActor () -> Void

    private var processingTask: Task<Void, Never>?
    private var currentBatchID: UUID?
    private(set) var lastCreatedBatchID: UUID?
    private var initialRecordingIDs: [UUID] = []
    private var activeSettingsSnapshot: FileTranscriptionSettingsSnapshot?
    private var hasPlayedCompletionSound = false
    private var schedulerContinuation: CheckedContinuation<Void, Never>?
    private let remoteAcquisitionPermits = AsyncPermitPool(limit: 2)
    private let remoteMetadataPermits = AsyncPermitPool(limit: 3)
    private let cloudTranscriptionPermits = AsyncPermitPool(
        limit: FileTranscriptionBatchService.cloudConcurrencyLimit
    )
    private let localTranscriptionPermits = AsyncPermitPool(limit: 1)

    init(
        preparer: FileTranscriptionBatchPreparing,
        transcriber: FileTranscriptionBatchTranscribing,
        recordingStore: FileTranscriptionBatchRecordingStoring,
        remoteExtractor: RemoteMediaExtracting? = nil,
        chromeProfile: @escaping @MainActor () -> ChromeProfile? = { nil },
        remoteMediaAuthorized: @escaping @MainActor () -> Bool = { true },
        batchPersistence: FileTranscriptionBatchPersisting? = nil,
        settingsSnapshot: @escaping @MainActor () -> FileTranscriptionSettingsSnapshot,
        playCompletionSound: @escaping @MainActor () -> Void
    ) {
        self.preparer = preparer
        self.transcriber = transcriber
        self.recordingStore = recordingStore
        self.batchPersistence = batchPersistence
        self.remoteExtractor = remoteExtractor
        self.chromeProfile = chromeProfile
        self.remoteMediaAuthorized = remoteMediaAuthorized
        self.settingsSnapshot = settingsSnapshot
        self.playCompletionSound = playCompletionSound
    }

    @discardableResult
    func beginBatch(urls: [URL]) -> Bool {
        beginBatch(urls: urls, name: "", description: "", existingRecordingIDs: [])
    }

    @discardableResult
    func beginBatch(
        urls: [URL],
        name: String,
        description: String,
        existingRecordingIDs: [UUID]
    ) -> Bool {
        beginBatch(
            urls: urls,
            remoteSources: [],
            name: name,
            description: description,
            existingRecordingIDs: existingRecordingIDs
        )
    }

    @discardableResult
    func beginBatch(remoteSources: [YouTubeRemoteMediaSource]) -> Bool {
        beginBatch(
            remoteSources: remoteSources,
            name: "",
            description: "",
            existingRecordingIDs: []
        )
    }

    @discardableResult
    func beginBatch(
        remoteSources: [YouTubeRemoteMediaSource],
        name: String,
        description: String,
        existingRecordingIDs: [UUID]
    ) -> Bool {
        beginBatch(
            urls: [],
            remoteSources: remoteSources,
            name: name,
            description: description,
            existingRecordingIDs: existingRecordingIDs
        )
    }

    @discardableResult
    func beginBatch(
        urls: [URL],
        remoteSources: [YouTubeRemoteMediaSource],
        name: String,
        description: String,
        existingRecordingIDs: [UUID],
        settings: FileTranscriptionSettingsSnapshot? = nil
    ) -> Bool {
        guard !isProcessing else { return false }
        guard !urls.isEmpty || !remoteSources.isEmpty || !existingRecordingIDs.isEmpty else {
            return false
        }
        batchError = nil
        if !remoteSources.isEmpty {
            guard remoteMediaAuthorized() else {
                batchError = "Confirm that you own this content or have permission to transcribe it."
                return false
            }
            guard chromeProfile() != nil else {
                batchError = "Select a browser session to transcribe YouTube URLs."
                return false
            }
        }
        resetFinishedBatchIfNeeded()
        guard currentBatchID == nil else { return false }
        // Check the engine before the batch exists: a refused batch would stay open with queued items
        // and block every new batch until the app restarts.
        let snapshot = settings ?? settingsSnapshot()
        if !urls.isEmpty || !remoteSources.isEmpty, let error = transcriber.preflightError(for: snapshot) {
            batchError = error
            return false
        }
        guard createPersistentBatch(
            name: name,
            description: description,
            existingRecordingIDs: existingRecordingIDs
        ) else { return false }
        if settings != nil { activeSettingsSnapshot = snapshot }
        add(urls: urls)
        add(remoteSources: remoteSources)
        startIfNeeded()
        finalizePersistentBatchIfFinished()
        return true
    }

    @discardableResult
    func append(
        to batch: TranscriptionBatch,
        urls: [URL],
        remoteSources: [YouTubeRemoteMediaSource],
        existingRecordingIDs: [UUID]
    ) -> Bool {
        guard !urls.isEmpty || !remoteSources.isEmpty || !existingRecordingIDs.isEmpty else {
            return false
        }
        if !remoteSources.isEmpty {
            guard remoteMediaAuthorized() else {
                batchError = "Confirm that you own this content or have permission to transcribe it."
                return false
            }
            guard chromeProfile() != nil else {
                batchError = "Select a browser session to transcribe YouTube URLs."
                return false
            }
        }
        if let currentBatchID {
            guard currentBatchID == batch.id else { return false }
            do {
                try batchPersistence?.addRecordingIDs(existingRecordingIDs, to: batch.id)
            } catch {
                batchError = "Could not update the transcription batch."
                return false
            }
            initialRecordingIDs.append(contentsOf: existingRecordingIDs.filter {
                !initialRecordingIDs.contains($0)
            })
            add(urls: urls)
            add(remoteSources: remoteSources)
            startIfNeeded()
            return true
        }
        resetFinishedBatchIfNeeded()
        guard currentBatchID == nil else { return false }

        do {
            try batchPersistence?.reopenBatch(batch.id)
            try batchPersistence?.addRecordingIDs(existingRecordingIDs, to: batch.id)
        } catch {
            batchError = "Could not reopen the transcription batch."
            return false
        }

        var seenRecordingIDs = Set<UUID>()
        currentBatchID = batch.id
        initialRecordingIDs = (batch.recordingIDs + existingRecordingIDs).filter {
            seenRecordingIDs.insert($0).inserted
        }
        items = batch.workItems ?? []
        batchError = nil
        add(urls: urls)
        add(remoteSources: remoteSources)
        startIfNeeded()
        finalizePersistentBatchIfFinished()
        return true
    }

    func resume(batch: TranscriptionBatch) {
        resume(batch: batch, retrying: Set(batch.retryableWorkItems.map(\.id)))
    }

    func resume(batch: TranscriptionBatch, retrying itemIDs: Set<UUID>) {
        guard canResume(batch: batch), let persistedItems = batch.workItems else {
            return
        }
        let retryableIDs = Set(batch.retryableWorkItems.map(\.id))
        let selectedIDs = itemIDs.intersection(retryableIDs)
        guard !selectedIDs.isEmpty else { return }
        do {
            try batchPersistence?.reopenBatch(batch.id)
        } catch {
            batchError = "Could not reopen the transcription batch."
            return
        }
        currentBatchID = batch.id
        initialRecordingIDs = batch.recordingIDs
        items = persistedItems.map { item in
            var item = item
            if item.status == .authorizationPaused { item.remoteMetadata = nil }
            if !item.status.isTerminal || item.status == .authorizationPaused {
                item.status = .failed
            }
            return item
        }
        retry(ids: selectedIDs)
    }

    func canResume(batch: TranscriptionBatch) -> Bool {
        !isProcessing
            && (currentBatchID == nil || currentBatchID == batch.id)
            && !(batch.workItems?.isEmpty ?? true)
    }

    func add(urls: [URL]) {
        if batchPersistence != nil, currentBatchID == nil {
            beginBatch(urls: urls)
            return
        }
        let existingURLs = Set(items.map(\.sourceURL.standardizedFileURL))
        var addedURLs = Set<URL>()
        let initialItemCount = items.count

        for url in urls {
            let standardizedURL = url.standardizedFileURL
            guard !existingURLs.contains(standardizedURL),
                  addedURLs.insert(standardizedURL).inserted
            else { continue }

            var item = BatchTranscriptionItem(sourceURL: standardizedURL)
            if let duplicate = recordingStore.completedDuplicate(
                sourceIdentity: item.sourceIdentity
            ) {
                item.status = .duplicate
                item.durationSeconds = duplicate.durationSeconds
                item.transcriptionText = duplicate.transcriptionText
                item.recordingID = duplicate.recordingID
                persistRecordingID(duplicate.recordingID)
            }
            items.append(item)
        }

        if items.count > initialItemCount {
            persistWorkItems()
            wakeScheduler()
        }
    }

    func add(remoteSources: [YouTubeRemoteMediaSource]) {
        if batchPersistence != nil, currentBatchID == nil {
            beginBatch(remoteSources: remoteSources)
            return
        }
        let existingIDs = Set(items.compactMap { $0.remoteSource?.mediaID })
        var addedIDs = Set<String>()
        let initialItemCount = items.count

        for source in remoteSources {
            guard !existingIDs.contains(source.mediaID),
                  addedIDs.insert(source.mediaID).inserted
            else { continue }

            var item = BatchTranscriptionItem(remoteSource: source)
            if let duplicate = recordingStore.completedDuplicate(
                remoteProvider: YouTubeRemoteMediaSource.provider,
                mediaID: source.mediaID
            ), canReuse(duplicate: duplicate) {
                apply(duplicate: duplicate, to: &item)
                persistRecordingID(duplicate.recordingID)
            }
            items.append(item)
        }

        if items.count > initialItemCount {
            persistWorkItems()
            wakeScheduler()
        }
    }

    private func resetFinishedBatchIfNeeded() {
        if !isProcessing, items.allSatisfy(\.status.isTerminal) {
            items.removeAll()
            activeSettingsSnapshot = nil
            hasPlayedCompletionSound = false
            currentBatchID = nil
            initialRecordingIDs = []
        }
    }

    private func createPersistentBatch(
        name: String,
        description: String,
        existingRecordingIDs: [UUID]
    ) -> Bool {
        initialRecordingIDs = existingRecordingIDs
        guard let batchPersistence else { return true }
        do {
            let batchID = try batchPersistence.createBatch(
                name: name,
                description: description,
                recordingIDs: existingRecordingIDs
            )
            currentBatchID = batchID
            lastCreatedBatchID = batchID
            return true
        } catch {
            batchError = "Could not create the transcription batch."
            return false
        }
    }

    private func persistRecordingID(_ recordingID: UUID) {
        guard let batchPersistence, let currentBatchID else { return }
        do {
            try batchPersistence.addRecordingIDs([recordingID], to: currentBatchID)
            try batchPersistence.replaceWorkItems(items, in: currentBatchID)
        } catch {
            batchError = "Could not save the transcription batch."
        }
    }

    private func finalizePersistentBatchIfFinished() {
        guard !isProcessing,
              items.allSatisfy(\.status.isTerminal),
              let batchPersistence,
              let currentBatchID
        else { return }
        do {
            try batchPersistence.replaceWorkItems(items, in: currentBatchID)
            try batchPersistence.replaceRecordingIDs(
                initialRecordingIDs + items.compactMap(\.recordingID),
                in: currentBatchID
            )
            try batchPersistence.closeBatch(currentBatchID)
            self.currentBatchID = nil
            initialRecordingIDs = []
        } catch {
            batchError = "Could not finish saving the transcription batch."
        }
    }

    func startIfNeeded() {
        guard processingTask == nil,
              items.contains(where: { $0.status == .queued })
        else { return }

        let snapshot = activeSettingsSnapshot ?? settingsSnapshot()
        if items.contains(where: { $0.status == .queued && $0.remoteSource != nil }) {
            guard remoteExtractor != nil else {
                batchError = RemoteMediaExtractorError.runtimeUnavailable.localizedDescription
                return
            }
            guard chromeProfile() != nil else {
                batchError = "Select a browser session to transcribe YouTube URLs."
                return
            }
        }
        if let error = transcriber.preflightError(for: snapshot) {
            batchError = error
            return
        }

        activeSettingsSnapshot = snapshot
        batchError = nil
        isProcessing = true
        processingTask = Task { [weak self] in
            await self?.processQueuedItems(settings: snapshot)
        }
    }

    func retry(ids: Set<UUID>) {
        guard !ids.isEmpty else { return }
        for index in items.indices where ids.contains(items[index].id) {
            guard items[index].status == .failed
                || items[index].status == .partialResult
                || items[index].status == .cancelled
                || items[index].status == .authorizationPaused
            else { continue }
            let isCaptionOnlyRetry = (items[index].status == .partialResult || items[index].remoteArtifactWork == .captionsOnly)
                && items[index].transcriptionText != nil
                && items[index].captionErrorMessage != nil
            if items[index].status == .authorizationPaused { items[index].remoteMetadata = nil }
            items[index].status = .queued
            items[index].errorMessage = nil
            if !isCaptionOnlyRetry {
                items[index].transcriptionText = nil
            } else {
                items[index].remoteArtifactWork = .captionsOnly
            }
            items[index].progressFraction = nil
            items[index].downloadedBytes = nil
            items[index].totalDownloadBytes = nil
            items[index].startedAt = nil
            items[index].finishedAt = nil
        }
        startIfNeeded()
    }

    func retryFailed() {
        retry(ids: Set(items.filter {
            $0.status == .failed || $0.status == .partialResult
        }.map(\.id)))
    }

    func retryAuthorization() {
        for index in items.indices where items[index].status == .authorizationPaused {
            items[index].status = .queued
            if items[index].remoteSource != nil { items[index].remoteMetadata = nil }
            items[index].errorMessage = nil
            items[index].finishedAt = nil
        }
        batchError = nil
        startIfNeeded()
    }

    func cancelAll() {
        for index in items.indices where !items[index].status.isTerminal {
            items[index].status = .cancelled
            items[index].finishedAt = Date()
        }
        processingTask?.cancel()
        wakeScheduler()
    }

    private func processQueuedItems(settings: FileTranscriptionSettingsSnapshot) async {
        let activityToken = ProcessInfo.processInfo.beginActivity(
            options: [.userInitiated, .idleSystemSleepDisabled],
            reason: "Transcribing imported media batch"
        )
        defer {
            ProcessInfo.processInfo.endActivity(activityToken)
            processingTask = nil
            activeItemIDs.removeAll()
            isProcessing = false
            let finishedBatch = !items.isEmpty && items.allSatisfy(\.status.isTerminal)
            if !Task.isCancelled, finishedBatch, !hasPlayedCompletionSound {
                hasPlayedCompletionSound = true
                playCompletionSound()
            }
            if !Task.isCancelled, items.contains(where: { $0.status == .queued }) {
                startIfNeeded()
            }
            finalizePersistentBatchIfFinished()
        }
        guard await preflightRemoteAuthorization() else { return }

        let hasRemoteWork = items.contains(where: {
            $0.remoteSource != nil && ($0.status == .queued || activeItemIDs.contains($0.id))
        })
        let concurrencyLimit = settings.provider == .cloud
            ? Self.cloudConcurrencyLimit
            : (hasRemoteWork ? 3 : 1)
        await withTaskGroup(of: Void.self) { group in
            while !Task.isCancelled {
                if items.contains(where: {
                    $0.status == .queued && $0.remoteSource != nil && $0.remoteMetadata == nil
                }) {
                    guard await preflightRemoteAuthorization() else { break }
                }

                while activeItemIDs.count < concurrencyLimit,
                      let itemID = nextQueuedItemID()
                {
                    activeItemIDs.insert(itemID)
                    group.addTask { [weak self] in
                        await self?.process(itemID: itemID, settings: settings)
                        await self?.didFinishProcessing(itemID)
                    }
                }

                guard !activeItemIDs.isEmpty else { break }
                await waitForSchedulerEvent()
            }

            group.cancelAll()
        }
    }

    private func preflightRemoteAuthorization() async -> Bool {
        let candidates = items.compactMap { item -> (UUID, YouTubeRemoteMediaSource)? in
            guard item.status == .queued,
                  item.remoteMetadata == nil,
                  let source = item.remoteSource
            else { return nil }
            return (item.id, source)
        }
        guard !candidates.isEmpty,
              let remoteExtractor,
              let profile = chromeProfile()
        else { return true }

        for (itemID, _) in candidates {
            update(itemID) { $0.status = .checkingLink }
        }

        var authorizationError: RemoteMediaExtractorError?
        await withTaskGroup(of: RemotePreflightOutcome.self) { group in
            for (itemID, source) in candidates {
                group.addTask { [remoteMetadataPermits] in
                    do {
                        try await remoteMetadataPermits.acquire()
                    } catch {
                        return .failed(itemID, error.localizedDescription)
                    }
                    do {
                        try Task.checkCancellation()
                        let metadata = try await remoteExtractor.metadata(
                            for: source,
                            session: profile
                        )
                        await remoteMetadataPermits.release()
                        return .metadata(itemID, metadata)
                    } catch let error as RemoteMediaExtractorError where error.requiresBrowserRecovery {
                        await remoteMetadataPermits.release()
                        return .authorizationRequired(itemID, error)
                    } catch {
                        await remoteMetadataPermits.release()
                        return .failed(itemID, error.localizedDescription)
                    }
                }
            }

            for await outcome in group {
                guard !Task.isCancelled else { continue }
                switch outcome {
                case let .metadata(itemID, metadata):
                    do {
                        try ImportedMediaAudioPreparer.validate(
                            durationSeconds: metadata.durationSeconds
                        )
                        update(itemID) {
                            $0.remoteMetadata = metadata
                            $0.durationSeconds = metadata.durationSeconds
                            $0.status = .queued
                        }
                    } catch {
                        update(itemID) {
                            $0.status = .failed
                            $0.errorMessage = error.localizedDescription
                            $0.finishedAt = Date()
                        }
                    }
                case let .authorizationRequired(itemID, error):
                    authorizationError = authorizationError ?? error
                    update(itemID) { $0.errorMessage = error.localizedDescription }
                case let .failed(itemID, message):
                    update(itemID) {
                        $0.status = .failed
                        $0.errorMessage = message
                        $0.finishedAt = Date()
                    }
                }
            }
        }

        guard !Task.isCancelled else { return false }
        if let authorizationError {
            pauseForAuthorization(authorizationError)
            return false
        }
        return true
    }

    private func didFinishProcessing(_ itemID: UUID) {
        activeItemIDs.remove(itemID)
        wakeScheduler()
    }

    private func waitForSchedulerEvent() async {
        await withCheckedContinuation { continuation in
            schedulerContinuation = continuation
        }
    }

    private func wakeScheduler() {
        let continuation = schedulerContinuation
        schedulerContinuation = nil
        continuation?.resume()
    }

    private func nextQueuedItemID() -> UUID? {
        items.first(where: {
            $0.status == .queued && !activeItemIDs.contains($0.id)
        })?.id
    }

    private func process(
        itemID: UUID,
        settings: FileTranscriptionSettingsSnapshot
    ) async {
        guard let item = items.first(where: { $0.id == itemID }) else { return }
        if item.remoteSource != nil {
            await processRemote(itemID: itemID, settings: settings)
        } else {
            await processLocal(itemID: itemID, settings: settings)
        }
    }

    private func processRemote(
        itemID: UUID,
        settings: FileTranscriptionSettingsSnapshot
    ) async {
        guard let initialIndex = index(of: itemID),
              let source = items[initialIndex].remoteSource,
              let remoteExtractor,
              let profile = chromeProfile()
        else { return }

        var recordingID = items[initialIndex].recordingID
        var downloadedAudio: RemoteDownloadedAudio?
        var temporaryAudio: ImportedMediaAudioPreparer.PreparedAudio?
        var selectedAudioURL: URL?
        var captionAttemptFailed = false

        defer {
            if recordingID != nil {
                downloadedAudio?.removeTemporaryFiles()
                updateCheckpoint(itemID) { $0.downloadedAudioURL = nil }
            }
            temporaryAudio?.removeTemporaryFile()
            if let selectedAudioURL { try? FileManager.default.removeItem(at: selectedAudioURL) }
        }

        do {
            try Task.checkCancellation()
            markStarted(itemID)

            var metadata = items[initialIndex].remoteMetadata
            let storedAudioURL = recordingID.flatMap {
                recordingStore.audioFileURL(recordingID: $0)
            }

            if items[initialIndex].remoteArtifactWork == .captionsOnly,
               let metadata
            {
                update(itemID) { $0.status = .retrievingCaptions }
                do {
                    let artifact = try await withRemoteAcquisitionPermit {
                        try await remoteExtractor.retrieveCaption(
                            for: source,
                            metadata: metadata,
                            session: profile
                        )
                    }
                    let artifacts = artifact.map { [$0] } ?? []
                    if let recordingID {
                        recordingStore.updateSourceCaptionArtifacts(
                            recordingID: recordingID,
                            artifacts: artifacts
                        )
                    }
                    update(itemID) {
                        $0.sourceCaptionArtifacts = artifacts
                        $0.captionErrorMessage = nil
                        $0.errorMessage = nil
                        $0.progressFraction = 1
                        $0.status = .completed
                        $0.remoteArtifactWork = .all
                        $0.finishedAt = Date()
                    }
                    return
                } catch let error as RemoteMediaExtractorError where error.requiresBrowserRecovery {
                    throw error
                } catch is CancellationError {
                    // MOD-3a: Stop during captions is a cancel, not a partial result.
                    throw CancellationError()
                } catch {
                    update(itemID) {
                        $0.status = .partialResult
                        $0.captionErrorMessage = "Source captions could not be retrieved."
                        $0.errorMessage = String(localized: "Source captions could not be retrieved.")
                        $0.finishedAt = Date()
                    }
                    return
                }
            }

            if storedAudioURL == nil {
                if metadata == nil {
                    update(itemID) { $0.status = .checkingLink }
                    metadata = try await remoteExtractor.metadata(for: source, session: profile)
                }
                guard let metadata else {
                    throw RemoteMediaExtractorError.malformedMetadata
                }
                try ImportedMediaAudioPreparer.validate(durationSeconds: metadata.durationSeconds)
                update(itemID) {
                    $0.remoteMetadata = metadata
                    $0.durationSeconds = metadata.durationSeconds
                    $0.status = .checkingDuplicate
                }

                if let duplicate = recordingStore.completedDuplicate(
                    remoteMetadata: metadata.source,
                    durationSeconds: metadata.durationSeconds
                ), canReuse(duplicate: duplicate) {
                    update(itemID) { apply(duplicate: duplicate, to: &$0) }
                    persistRecordingID(duplicate.recordingID)
                    return
                }

                if let checkpointURL = items[initialIndex].downloadedAudioURL,
                   FileManager.default.fileExists(atPath: checkpointURL.path)
                {
                    downloadedAudio = RemoteDownloadedAudio(
                        fileURL: checkpointURL,
                        temporaryDirectory: checkpointURL.deletingLastPathComponent()
                    )
                } else {
                    let acquisition = try await withRemoteAcquisitionPermit {
                        if items[initialIndex].remoteArtifactWork != .transcriptOnly,
                           items[initialIndex].sourceCaptionArtifacts.isEmpty
                        {
                            update(itemID) { $0.status = .retrievingCaptions }
                            do {
                                if let caption = try await remoteExtractor.retrieveCaption(
                                    for: source,
                                    metadata: metadata,
                                    session: profile
                                ) {
                                    update(itemID) { $0.sourceCaptionArtifacts = [caption] }
                                }
                            } catch let error as RemoteMediaExtractorError where error.requiresBrowserRecovery {
                                throw error
                            } catch is CancellationError {
                                // MOD-3a: Stop during captions downloads nothing.
                                throw CancellationError()
                            } catch {
                                captionAttemptFailed = true
                                update(itemID) {
                                    $0.captionErrorMessage = "Source captions could not be retrieved."
                                }
                            }
                        }

                        try Task.checkCancellation()
                        update(itemID) {
                            $0.status = .downloading
                            $0.progressFraction = nil
                        }
                        return try await remoteExtractor.downloadAudio(
                            for: source,
                            metadata: metadata,
                            session: profile
                        ) { [weak self] progress in
                            Task { @MainActor in
                                self?.update(itemID) {
                                    $0.downloadedBytes = progress.downloadedBytes
                                    $0.totalDownloadBytes = progress.totalBytes
                                    $0.progressFraction = progress.fractionCompleted
                                }
                            }
                        }
                    }
                    downloadedAudio = acquisition
                    update(itemID) {
                        $0.downloadedAudioURL = acquisition.fileURL
                        $0.status = .preparing
                    }
                }
                try Task.checkCancellation()

                guard let downloadedAudio else {
                    throw RemoteMediaExtractorError.acquisitionFailed
                }
                update(itemID) {
                    $0.status = .preparing
                    $0.progressFraction = nil
                }
                let prepared = try await preparer.prepare(sourceURL: downloadedAudio.fileURL)
                temporaryAudio = prepared
                try Task.checkCancellation()

                recordingID = recordingStore.savePreparedAudio(
                    at: prepared.fileURL,
                    durationSeconds: prepared.durationSeconds,
                    remoteMetadata: metadata.source,
                    sourceCaptionArtifacts: item(withID: itemID)?.sourceCaptionArtifacts ?? []
                )
                if let recordingID {
                    update(itemID) { $0.recordingID = recordingID }
                    persistRecordingID(recordingID)
                    recordingStore.markProcessing(recordingID: recordingID)
                }
            } else if let recordingID {
                recordingStore.markProcessing(recordingID: recordingID)
            }

            let availableAudioURL = recordingID.flatMap { recordingStore.audioFileURL(recordingID: $0) }
                ?? temporaryAudio?.fileURL
                ?? storedAudioURL
            guard let originalAudioURL = availableAudioURL else { throw CocoaError(.fileNoSuchFile) }
            let audioURL = try await prepareSelectedAudio(
                fileURL: originalAudioURL,
                recordingID: recordingID,
                itemID: itemID
            )
            if audioURL != originalAudioURL { selectedAudioURL = audioURL }

            update(itemID) {
                $0.status = settings.provider == .cloud ? .uploading : .processing
                $0.progressFraction = nil
            }
            let transcript = try await transcribeWithPermit(
                audioFileURL: audioURL,
                settings: settings,
                source: item(withID: itemID)?.displayName ?? audioURL.lastPathComponent,
                sourceDurationSeconds: item(withID: itemID)?.durationSeconds,
                itemID: itemID
            ) { [weak self] progressUpdate in
                Task { @MainActor in
                    self?.apply(progressUpdate: progressUpdate, to: itemID)
                }
            }
            try Task.checkCancellation()

            if let recordingID {
                recordingStore.markCompleted(
                    recordingID: recordingID,
                    transcript: transcript,
                    provenance: GeneratedTranscriptProvenance(provider: settings.provider.rawValue),
                    engine: settings.engineLabel
                )
            }
            update(itemID) {
                $0.status = captionAttemptFailed ? .partialResult : .completed
                $0.progressFraction = 1
                $0.finishedAt = Date()
                $0.transcriptionText = transcript.text
                $0.errorMessage = captionAttemptFailed ? $0.captionErrorMessage : nil
            }
        } catch let error as RemoteMediaExtractorError where error.requiresBrowserRecovery {
            update(itemID) { $0.errorMessage = error.localizedDescription }
            pauseForAuthorization(error)
        } catch is CancellationError {
            if item(withID: itemID)?.status == .authorizationPaused { return }
            if let recordingID {
                recordingStore.markUnprocessed(recordingID: recordingID)
            }
            update(itemID) {
                $0.status = .cancelled
                $0.finishedAt = Date()
                $0.errorMessage = nil
            }
        } catch {
            let message = error.localizedDescription
            if let recordingID {
                recordingStore.markFailed(recordingID: recordingID, error: message)
            }
            update(itemID) {
                $0.status = $0.sourceCaptionArtifacts.isEmpty ? .failed : .partialResult
                $0.finishedAt = Date()
                $0.errorMessage = message
            }
        }
    }

    private func processLocal(
        itemID: UUID,
        settings: FileTranscriptionSettingsSnapshot
    ) async {
        guard let initialIndex = index(of: itemID) else { return }

        var recordingID = items[initialIndex].recordingID
        var audioURL: URL?
        var temporaryAudio: ImportedMediaAudioPreparer.PreparedAudio?
        var selectedAudioURL: URL?
        defer {
            temporaryAudio?.removeTemporaryFile()
            if let selectedAudioURL { try? FileManager.default.removeItem(at: selectedAudioURL) }
        }

        do {
            try Task.checkCancellation()
            markStarted(itemID)

            let storedAudioURL = recordingID.flatMap {
                recordingStore.audioFileURL(recordingID: $0)
            }
            if let recordingID, let storedAudioURL {
                audioURL = storedAudioURL
                recordingStore.markProcessing(recordingID: recordingID)
            } else {
                update(itemID) {
                    $0.status = .preparing
                }

                let preparedAudio = try await preparer.prepare(
                    sourceURL: items[initialIndex].sourceURL
                )
                temporaryAudio = preparedAudio
                try Task.checkCancellation()

                audioURL = preparedAudio.fileURL
                update(itemID) { $0.durationSeconds = preparedAudio.durationSeconds }

                recordingID = recordingStore.savePreparedAudio(
                    at: preparedAudio.fileURL,
                    durationSeconds: preparedAudio.durationSeconds,
                    sourceIdentity: items[initialIndex].sourceIdentity
                )
                if let recordingID {
                    update(itemID) { $0.recordingID = recordingID }
                    persistRecordingID(recordingID)
                    recordingStore.markProcessing(recordingID: recordingID)
                }
            }

            guard let originalAudioURL = audioURL else {
                throw CocoaError(.fileNoSuchFile)
            }
            let audioURL = try await prepareSelectedAudio(
                fileURL: originalAudioURL,
                recordingID: recordingID,
                itemID: itemID
            )
            if audioURL != originalAudioURL { selectedAudioURL = audioURL }

            update(itemID) { $0.status = settings.provider == .cloud ? .uploading : .processing }
            let transcript = try await transcribeWithPermit(
                audioFileURL: audioURL,
                settings: settings,
                source: item(withID: itemID)?.displayName ?? audioURL.lastPathComponent,
                sourceDurationSeconds: item(withID: itemID)?.durationSeconds,
                itemID: itemID
            ) { [weak self] progressUpdate in
                Task { @MainActor in
                    self?.apply(progressUpdate: progressUpdate, to: itemID)
                }
            }
            try Task.checkCancellation()

            if let recordingID {
                recordingStore.markCompleted(
                    recordingID: recordingID,
                    transcript: transcript,
                    provenance: GeneratedTranscriptProvenance(provider: settings.provider.rawValue),
                    engine: settings.engineLabel
                )
            }
            update(itemID) {
                $0.status = .completed
                $0.progressFraction = 1
                $0.finishedAt = Date()
                $0.transcriptionText = transcript.text
                $0.errorMessage = nil
            }
        } catch is CancellationError {
            if let recordingID {
                recordingStore.markUnprocessed(recordingID: recordingID)
            }
            update(itemID) {
                $0.status = .cancelled
                $0.finishedAt = Date()
                $0.errorMessage = nil
            }
        } catch {
            let message = error.localizedDescription
            if let recordingID {
                recordingStore.markFailed(recordingID: recordingID, error: message)
            }
            update(itemID) {
                $0.status = .failed
                $0.finishedAt = Date()
                $0.errorMessage = message
            }
        }
    }

    private func pauseForAuthorization(_ error: RemoteMediaExtractorError) {
        batchError = error.localizedDescription
        for index in items.indices where items[index].remoteSource != nil
            && !items[index].status.isTerminal
        {
            items[index].status = .authorizationPaused
            items[index].errorMessage = items[index].errorMessage ?? error.localizedDescription
            items[index].finishedAt = nil
        }
        persistWorkItems()
        processingTask?.cancel()
        wakeScheduler()
    }

    private func prepareSelectedAudio(fileURL: URL, recordingID: UUID?, itemID: UUID) async throws -> URL {
        guard let recordingID, let recording = recordingStore.storedRecording(recordingID: recordingID)
        else { return fileURL }
        update(itemID) { $0.durationSeconds = recording.effectiveDurationSeconds }
        return try await AudioTrimService.prepareAudio(fileURL: fileURL, range: recording.trimRange)
    }

    private func transcribeWithPermit(
        audioFileURL: URL,
        settings: FileTranscriptionSettingsSnapshot,
        source: String,
        sourceDurationSeconds: TimeInterval?,
        itemID: UUID,
        onUpdate: @escaping (JobProgressUpdate) -> Void
    ) async throws -> GeneratedTranscript {
        let permits = settings.provider == .cloud
            ? cloudTranscriptionPermits
            : localTranscriptionPermits
        try await permits.acquire()
        do {
            try Task.checkCancellation()
            let currentRange = item(withID: itemID)?.recordingID.flatMap {
                recordingStore.storedRecording(recordingID: $0)?.trimRange
            }
            if item(withID: itemID)?.cloudJobTrimRange != currentRange {
                updateCheckpoint(itemID) {
                    $0.cloudJobID = nil
                    $0.cloudJobTrimRange = nil
                }
            }
            let result = try await transcriber.transcribe(
                audioFileURL: audioFileURL,
                settings: settings,
                source: source,
                sourceDurationSeconds: sourceDurationSeconds,
                resumeJobID: item(withID: itemID)?.cloudJobID,
                onJobSubmitted: { [weak self] jobID in
                    self?.updateCheckpoint(itemID) {
                        $0.cloudJobID = jobID
                        $0.cloudJobTrimRange = currentRange
                    }
                },
                onUpdate: onUpdate
            )
            await permits.release()
            return result
        } catch {
            await permits.release()
            // A failed job must not be resumed on retry; a cancelled or interrupted one may still finish.
            if !(error is CancellationError), !JobWaitInterruptedError.jobMayStillFinish(after: error),
               item(withID: itemID)?.cloudJobID != nil {
                updateCheckpoint(itemID) {
                    $0.cloudJobID = nil
                    $0.cloudJobTrimRange = nil
                }
            }
            throw error
        }
    }

    private func withRemoteAcquisitionPermit<T>(
        _ operation: () async throws -> T
    ) async throws -> T {
        try await remoteAcquisitionPermits.acquire()
        do {
            try Task.checkCancellation()
            let result = try await operation()
            await remoteAcquisitionPermits.release()
            return result
        } catch {
            await remoteAcquisitionPermits.release()
            throw error
        }
    }

    private func apply(
        duplicate: BatchTranscriptionDuplicate,
        to item: inout BatchTranscriptionItem
    ) {
        item.durationSeconds = duplicate.durationSeconds
        item.transcriptionText = duplicate.transcriptionText
        item.sourceCaptionArtifacts = duplicate.sourceCaptionArtifacts
        item.recordingID = duplicate.recordingID
        let hasTranscript = !(duplicate.transcriptionText?.isEmpty ?? true)
        let hasCaptions = !duplicate.sourceCaptionArtifacts.isEmpty
        if hasTranscript, hasCaptions {
            item.status = .duplicate
            item.remoteArtifactWork = .all
            item.progressFraction = 1
            item.finishedAt = Date()
        } else {
            item.status = .queued
            item.remoteArtifactWork = hasTranscript ? .captionsOnly : .transcriptOnly
            item.progressFraction = nil
            item.finishedAt = nil
        }
    }

    private func canReuse(duplicate: BatchTranscriptionDuplicate) -> Bool {
        if !(duplicate.transcriptionText?.isEmpty ?? true) {
            return true
        }
        return !duplicate.sourceCaptionArtifacts.isEmpty
            && recordingStore.audioFileURL(recordingID: duplicate.recordingID) != nil
    }

    private func item(withID itemID: UUID) -> BatchTranscriptionItem? {
        items.first(where: { $0.id == itemID })
    }

    private func markStarted(_ itemID: UUID) {
        update(itemID) {
            $0.startedAt = Date()
            $0.finishedAt = nil
            $0.progressFraction = nil
            $0.errorMessage = nil
        }
    }

    private func apply(progressUpdate: JobProgressUpdate, to itemID: UUID) {
        update(itemID) { item in
            guard !item.status.isTerminal else { return }
            switch progressUpdate.status {
            case .queued:
                item.status = .queued
            case .uploading:
                item.status = .uploading
            case .processing:
                item.status = .processing
            case .finalizing:
                item.status = .finalizing
            case .completed:
                break
            case .error:
                item.status = .failed
            }
            item.progressFraction = progressUpdate.fractionCompleted
        }
    }

    private func index(of itemID: UUID) -> Int? {
        items.firstIndex(where: { $0.id == itemID })
    }

    /// Returns true when it wrote a checkpoint.
    @discardableResult
    private func update(
        _ itemID: UUID,
        _ mutation: (inout BatchTranscriptionItem) -> Void
    ) -> Bool {
        guard let index = index(of: itemID) else { return false }
        let before = items[index]
        mutation(&items[index])
        // MOD-4: a resume point or a finished item is written at once; a status-only change up to 0.5 s later.
        if BatchCheckpointKey(before) != BatchCheckpointKey(items[index]) {
            persistWorkItems(.checkpoint)
            return true
        } else if items[index].status != before.status {
            persistWorkItems(.progress)
        }
        return false
    }

    /// `update`, then a synchronous write of the items unless `update` already wrote them.
    private func updateCheckpoint(
        _ itemID: UUID,
        _ mutation: (inout BatchTranscriptionItem) -> Void
    ) {
        if !update(itemID, mutation) {
            persistWorkItems(.checkpoint)
        }
    }

    private func persistWorkItems(_ durability: BatchWriteDurability = .checkpoint) {
        guard let batchPersistence, let currentBatchID else { return }
        do {
            try batchPersistence.replaceWorkItems(items, in: currentBatchID, durability: durability)
        } catch {
            batchError = "Could not save the transcription batch."
        }
    }
}

private final class LiveFileTranscriptionBatchTranscriber: FileTranscriptionBatchTranscribing {
    func preflightError(for settings: FileTranscriptionSettingsSnapshot) -> String? {
        if let message = settings.unavailableMessage { return message }
        if settings.onDeviceEngineID != nil {
            return OnDeviceEngines.engine(id: settings.onDeviceEngineID) == nil ? OnDeviceEngines.notReadyMessage : nil
        }
        guard AuthService.hasStoredSession else { return String(localized: "Sign in to use Diduny transcription.") }
        switch settings.provider {
        case .cloud:
            return AuthService.hasStoredSession ? nil : "Log in to use Cloud transcription."
        case .local:
            guard let model = WhisperModelManager.availableModels.first(where: {
                $0.name == settings.localModelName
            }), WhisperModelManager.shared.isModelDownloaded(model)
            else {
                return String(localized: "Download a local Whisper model in Settings to transcribe files and YouTube.")
            }
            return nil
        }
    }

    func transcribe(
        audioFileURL: URL,
        settings: FileTranscriptionSettingsSnapshot,
        source: String,
        sourceDurationSeconds: TimeInterval?,
        resumeJobID: String?,
        onJobSubmitted: @escaping (String) -> Void,
        onUpdate: @escaping (JobProgressUpdate) -> Void
    ) async throws -> GeneratedTranscript {
        if let engine = OnDeviceEngines.engine(id: settings.onDeviceEngineID) {
            onUpdate(JobProgressUpdate(status: .processing))
            let language = OnDeviceLanguage.engineArgument(hints: settings.languageHints)
            return GeneratedTranscript(text: try await engine.transcribe(audioFileURL, language: language).text)
        }
        switch settings.provider {
        case .cloud:
            var config: [String: Any] = ["mode": "transcribe"]
            if !settings.languageHints.isEmpty {
                config["language_hints"] = settings.languageHints
                config["language_hints_strict"] = true
            }
            SpeechUserContext.current().apply(to: &config)
            let service = AsyncTranscriptionJobService()
            if let resumeJobID {
                return try await service.resumeFileDetailed(
                    jobID: resumeJobID,
                    config: config,
                    onProgressUpdate: onUpdate
                )
            }
            return try await service.transcribeFileDetailedWithRetry(
                audioFileURL: audioFileURL,
                config: config,
                source: source,
                sourceDurationSeconds: sourceDurationSeconds,
                onSubmitted: onJobSubmitted,
                onProgressUpdate: onUpdate
            )
        case .local:
            onUpdate(JobProgressUpdate(status: .processing))
            let service = WhisperTranscriptionService()
            service.modelNameOverride = settings.localModelName
            // A nonisolated async method: the conversion runs off the main actor, block by block (MOD-2).
            return try await service.transcribeDetailed(audioURL: audioFileURL)
        }
    }
}

@MainActor
final class LiveFileTranscriptionBatchRecordingStore: FileTranscriptionBatchRecordingStoring {
    private let storage: RecordingsLibraryStorage

    init(storage: RecordingsLibraryStorage? = nil) {
        self.storage = storage ?? .shared
    }

    func storedRecording(recordingID: UUID) -> Recording? {
        storage.recordings.first { $0.id == recordingID }
    }

    func completedDuplicate(sourceIdentity: ImportedMediaIdentity) -> BatchTranscriptionDuplicate? {
        guard let sourceFileSizeBytes = sourceIdentity.fileSizeBytes else { return nil }
        guard let recording = storage.recordings.first(where: {
            $0.type == .fileTranscription
                && representsFullSource($0)
                && ($0.status == .transcribed || $0.status == .translated)
                && $0.sourceFileName?.localizedCaseInsensitiveCompare(sourceIdentity.fileName) == .orderedSame
                && $0.sourceFileSizeBytes == sourceFileSizeBytes
                && !($0.transcriptionText?.isEmpty ?? true)
        }), let transcriptionText = recording.transcriptionText
        else { return nil }

        return BatchTranscriptionDuplicate(
            recordingID: recording.id,
            transcriptionText: transcriptionText,
            durationSeconds: recording.durationSeconds
        )
    }

    func completedDuplicate(
        remoteProvider: String,
        mediaID: String
    ) -> BatchTranscriptionDuplicate? {
        guard let recording = storage.recordings.first(where: {
            representsFullSource($0)
                && $0.remoteSource?.provider == remoteProvider
                && $0.remoteSource?.mediaID == mediaID
                && hasReusableArtifact($0)
        }) else { return nil }
        return duplicate(from: recording)
    }

    func completedDuplicate(
        remoteMetadata: RemoteMediaSourceMetadata,
        durationSeconds: TimeInterval
    ) -> BatchTranscriptionDuplicate? {
        guard let recording = storage.recordings.first(where: {
            representsFullSource($0) && RemoteRecordingDuplicateMatcher.matches(
                $0,
                metadata: remoteMetadata,
                durationSeconds: durationSeconds
            )
        }) else { return nil }
        if recording.remoteSource == nil {
            storage.updateRemoteArtifacts(id: recording.id, remoteSource: remoteMetadata)
        }
        return duplicate(from: recording)
    }

    func savePreparedAudio(
        at audioURL: URL,
        durationSeconds: TimeInterval,
        sourceIdentity: ImportedMediaIdentity
    ) -> UUID? {
        storage.saveRecording(
            audioURL: audioURL,
            type: .fileTranscription,
            duration: durationSeconds,
            sourceFileName: sourceIdentity.fileName,
            sourceFileSizeBytes: sourceIdentity.fileSizeBytes
        )
    }

    func savePreparedAudio(
        at audioURL: URL,
        durationSeconds: TimeInterval,
        remoteMetadata: RemoteMediaSourceMetadata,
        sourceCaptionArtifacts: [TranscriptArtifact]
    ) -> UUID? {
        storage.saveRecording(
            audioURL: audioURL,
            type: .fileTranscription,
            duration: durationSeconds,
            sourceFileName: remoteMetadata.title,
            remoteSource: remoteMetadata,
            sourceCaptionArtifacts: sourceCaptionArtifacts
        )
    }

    func audioFileURL(recordingID: UUID) -> URL? {
        guard let recording = storage.recordings.first(where: { $0.id == recordingID }) else {
            return nil
        }
        let url = storage.audioFileURL(for: recording)
        return FileManager.default.fileExists(atPath: url.path) ? url : nil
    }

    func markProcessing(recordingID: UUID) {
        storage.updateRecording(id: recordingID, status: .processing, error: nil)
    }

    func markCompleted(
        recordingID: UUID,
        transcript: GeneratedTranscript,
        provenance: GeneratedTranscriptProvenance?,
        engine: String?
    ) {
        let provider = provenance?.provider ?? TranscriptionProvider.cloud.rawValue
        storage.completeTranscription(
            id: recordingID,
            status: .transcribed,
            text: transcript.text,
            segments: transcript.segments.isEmpty ? nil : transcript.segments,
            generatedTranscriptProvenance: provenance,
            kind: provider == TranscriptionProvider.local.rawValue ? .local : .cloud,
            provider: provider,
            engine: engine
        )
    }

    func markFailed(recordingID: UUID, error: String) {
        storage.updateRecording(id: recordingID, status: .failed, error: error)
    }

    func markUnprocessed(recordingID: UUID) {
        storage.updateRecording(id: recordingID, status: .unprocessed, error: nil)
    }

    func updateSourceCaptionArtifacts(recordingID: UUID, artifacts: [TranscriptArtifact]) {
        storage.updateRemoteArtifacts(id: recordingID, sourceCaptionArtifacts: artifacts)
    }

    private func representsFullSource(_ recording: Recording) -> Bool {
        recording.trimRange == nil && recording.resolvedTranscriptHistory.last?.sourceTrimRange == nil
    }

    private func hasReusableArtifact(_ recording: Recording) -> Bool {
        !(recording.transcriptionText?.isEmpty ?? true)
            || !(recording.sourceCaptionArtifacts?.isEmpty ?? true)
    }

    private func duplicate(from recording: Recording) -> BatchTranscriptionDuplicate {
        BatchTranscriptionDuplicate(
            recordingID: recording.id,
            transcriptionText: recording.transcriptionText,
            durationSeconds: recording.durationSeconds,
            sourceCaptionArtifacts: recording.sourceCaptionArtifacts ?? []
        )
    }
}
