import AVFoundation
import Foundation

struct RecordingDeletionStagedFile: Codable, Equatable {
    let originalPath: String
    let stagedPath: String
}

extension Notification.Name {
    /// Posted by `completeTranscription` with the recording's `id` in `userInfo`; the object is the storage.
    static let recordingTranscriptCompleted = Notification.Name("ua.com.rmarinsky.diduny.recordingTranscriptCompleted")
}

/// The journal of one delete. Format 1 (builds before LIB-5) holds the whole library in `recordings`; format 2
/// holds only the deleted rows and the order, and lives under other file names (`DeletionJournalFiles`).
struct RecordingDeletionRecovery: Codable, Equatable {
    let recordings: [Recording]
    let batches: [TranscriptionBatch]?
    let stagedFiles: [RecordingDeletionStagedFile]
    let deferredBatchArtifactPaths: [String]?
    let rollbackApplied: Bool?
    /// 2 in a format 2 journal (LIB-5); nil in format 1.
    let format: Int?
    /// Format 2: only the rows being deleted, with their full content.
    let deletedRecordings: [Recording]?
    /// Format 2: the order of this build's rows before the delete.
    let orderedIDs: [UUID]?

    init(
        recordings: [Recording],
        batches: [TranscriptionBatch]? = nil,
        stagedFiles: [RecordingDeletionStagedFile],
        deferredBatchArtifactPaths: [String]? = nil,
        rollbackApplied: Bool? = nil,
        format: Int? = nil,
        deletedRecordings: [Recording]? = nil,
        orderedIDs: [UUID]? = nil
    ) {
        self.recordings = recordings
        self.batches = batches
        self.stagedFiles = stagedFiles
        self.deferredBatchArtifactPaths = deferredBatchArtifactPaths
        self.rollbackApplied = rollbackApplied
        self.format = format
        self.deletedRecordings = deletedRecordings
        self.orderedIDs = orderedIDs
    }
}

/// The three files of one delete-journal format (LIB-5).
struct DeletionJournalFiles {
    let recovery: URL
    let cleanup: URL
    let commit: URL

    /// Format 1, written by builds before LIB-5. This build reads it (a delete an older build left pending) and
    /// never writes it, so an older build finds exactly the files an older build would have left.
    static func formatOne(in directory: URL) -> DeletionJournalFiles {
        DeletionJournalFiles(recovery: directory.appendingPathComponent("recordings_delete_recovery.json"),
                             cleanup: directory.appendingPathComponent("recordings_delete_cleanup.json"),
                             commit: directory.appendingPathComponent("recordings_delete_commit.json"))
    }

    /// Format 2. Its own names: a build without LIB-5 never reads, marks or cleans a pending format 2 delete
    /// (with the old cleanup name it would delete the staged audio of a delete that did not commit). Keep this
    /// reader even if the format 2 writer is ever reverted (spec 04 LIB-5 §9).
    static func formatTwo(in directory: URL) -> DeletionJournalFiles {
        DeletionJournalFiles(recovery: directory.appendingPathComponent("recordings_delete_recovery.v2.json"),
                             cleanup: directory.appendingPathComponent("recordings_delete_cleanup.v2.json"),
                             commit: directory.appendingPathComponent("recordings_delete_commit.v2.json"))
    }
}

/// The steps of a delete, for the crash-matrix tests (LIB-5). Test seam: the app passes no hook.
enum DeletionStep: Equatable {
    case recoveryWritten, fileStaged(Int), cleanupWritten, rowsSynced, batchesUpdated, commitWritten
    case commitCleanupWritten, recoveryRemoved, stagedRemoved, commitRemoved
}

/// `crash` stops the delete at that step at once, with no rollback: a simulated process death (tests only).
enum DeletionHookAction { case proceed, crash }

@Observable
@MainActor
final class RecordingsLibraryStorage {
    static let shared = RecordingsLibraryStorage()

    nonisolated static var hasPersistedLibrary: Bool {
        hasPersistedLibrary(in: defaultAppDirectory)
    }

    nonisolated static func hasPersistedLibrary(in appDirectory: URL) -> Bool {
        if LibraryDatabase.hasIndex(in: appDirectory) { return true }

        let recordingsURL = appDirectory.appendingPathComponent("Recordings")
        return (try? FileManager.default.contentsOfDirectory(atPath: recordingsURL.path).isEmpty) == false
    }

    /// The app's library folder, known without loading the library (the instance lock lives there).
    nonisolated static var defaultAppDirectory: URL {
        let appSupport = FileManager.default.urls(
            for: .applicationSupportDirectory,
            in: .userDomainMask
        ).first!
        let bundleID = Bundle.main.bundleIdentifier ?? "Diduny"
        return appSupport.appendingPathComponent(bundleID)
    }

    /// +1 on every change of own or other-build rows. Observable: views may `onChange(of:)` it
    /// instead of comparing whole arrays.
    private(set) var libraryRevision = 0

    // `didSet` must not read `oldValue`: that would copy the whole array on every in-place row write.
    private(set) var recordings: [Recording] = [] {
        didSet {
            libraryRevision &+= 1
            ownRevision &+= 1
            cachedLibrary = nil
            cachedUsageRows = nil
            cachedIDIndex = nil
        }
    }

    // Derived values, rebuilt on the first read after a change. Not tracked: the getters read the
    // tracked arrays first, so views still observe those.
    @ObservationIgnored private var cachedLibrary: [Recording]?
    @ObservationIgnored private var cachedUsageRows: [UsageStatRow]?
    @ObservationIgnored private var cachedIDIndex: [UUID: Int]?
    @ObservationIgnored let derived = RecordingDerivedCache()
    /// +1 on every change of `recordings` (not of the other build's rows); the search index is used only while it
    /// holds the rows of the current own revision (LIB-1b).
    @ObservationIgnored private var ownRevision = 0
    /// The own revision the search index holds; nil until the first full catch-up.
    @ObservationIgnored private var searchIndexRevision: Int?
    @ObservationIgnored private var searchIndexReader: LibrarySearchIndexReader?
    #if DEBUG
        /// Tests: searches answered through the index and by the scan.
        private(set) var searchRoutes = (index: 0, scan: 0)
        /// Tests: the index holds the rows in memory.
        var searchIndexReadyForTests: Bool { searchIndexRevision == ownRevision && searchIndexReader != nil }
    #endif

    /// True once the metadata file was read and decoded. While false, `recordings` being empty
    /// says nothing about what is on disk, so nothing may treat it as "every recording was deleted".
    private(set) var hasLoadedLibrary = false
    /// True when the last load kept every decoded row, so `recordings` (even empty) is the
    /// whole library. Rows hidden because their audio is missing make it false.
    private(set) var loadIsComplete = false
    /// The other build's library (production ↔ DEV), read-only: never written, pruned or deleted from here.
    private(set) var otherBuildRecordings: [Recording] = [] {
        didSet {
            libraryRevision &+= 1
            cachedLibrary = nil
        }
    }

    private var otherBuildIDs: Set<UUID> = []

    /// This build's recordings plus the other build's; an ID present in both shows this build's row.
    /// Built once per change (LIB-0); the same input order and sort as before, so the same rows.
    var libraryRecordings: [Recording] {
        let own = recordings
        let other = otherBuildRecordings
        if let cachedLibrary { return cachedLibrary }
        let merged: [Recording]
        if other.isEmpty {
            merged = own
        } else {
            let ownIDs = Set(own.map(\.id))
            merged = (own + other.filter { !ownIDs.contains($0.id) })
                .sorted { $0.createdAt > $1.createdAt }
        }
        cachedLibrary = merged
        return merged
    }

    /// True for a row that lives in the other build's library and cannot be changed from here.
    func isOtherBuildRecording(_ id: UUID) -> Bool {
        otherBuildIDs.contains(id) && idIndex[id] == nil
    }

    /// This build's row with this id.
    func recording(id: UUID) -> Recording? {
        idIndex[id].map { recordings[$0] }
    }

    /// Row position by id, built once per change of `recordings`; the first row of an id wins.
    private var idIndex: [UUID: Int] {
        let own = recordings
        if let cachedIDIndex { return cachedIDIndex }
        var index: [UUID: Int] = [:]
        index.reserveCapacity(own.count)
        for (position, recording) in own.enumerated() where index[recording.id] == nil {
            index[recording.id] = position
        }
        cachedIDIndex = index
        return index
    }

    /// Position of the row for a mutator: the index when it is already built, else a scan
    /// (never more work than the scan it replaces). Use it before any other change of `recordings`.
    private func position(of id: UUID) -> Int? {
        if let cachedIDIndex { return cachedIDIndex[id] }
        return recordings.firstIndex { $0.id == id }
    }

    /// Ids of `libraryRecordings` rows that match the query; nil means no filter (blank query).
    /// The same rule as `Recording.matchesSearch`, over each row's cached search key (LIB-1a).
    func search(_ query: String) -> Set<UUID>? {
        let needle = query.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !needle.isEmpty else { return nil }
        if let hits = searchThroughIndex(needle) { return hits }
        #if DEBUG
            searchRoutes.scan += 1
        #endif
        var hits = Set<UUID>()
        for row in libraryRecordings where derived.searchKey(for: row).contains(needle) { hits.insert(row.id) }
        return hits
    }

    /// LIB-1b (`perfSearchIndex`): own rows from the trigram index, each checked with the same `contains` on its
    /// search key (the index only narrows), plus the other build's rows by the scan (they are not in this file).
    /// nil = use the scan: no index, the index is behind the rows in memory, or a query the index cannot answer
    /// without missing a row.
    private func searchThroughIndex(_ needle: String) -> Set<UUID>? {
        guard let indexed = searchIndexRevision, indexed == ownRevision, let reader = searchIndexReader,
              let phrase = Self.indexQuery(needle) else { return nil }
        let candidates: Set<UUID>
        do {
            candidates = try reader.candidates(phrase)
        } catch {
            Log.app.error("[LibraryDerived] search index unavailable for this session: \(String(describing: error))")
            searchIndexReader = nil
            return nil
        }
        #if DEBUG
            searchRoutes.index += 1
        #endif
        let positions = idIndex
        var hits = Set<UUID>()
        for id in candidates {
            guard let position = positions[id] else { continue }
            if derived.searchKey(for: recordings[position]).contains(needle) { hits.insert(id) }
        }
        for row in otherBuildRecordings where positions[row.id] == nil && derived.searchKey(for: row).contains(needle) {
            hits.insert(row.id)
        }
        return hits
    }

    /// The FTS5 phrase for a trimmed, lowercased query, or nil when the index could miss a match: fewer than 3
    /// scalars (trigrams), or a Character that is not one scalar, a combining mark or a control character. Under
    /// these rules a `contains` match of the query implies its NFC scalars occur in the NFC indexed text.
    nonisolated static func indexQuery(_ needle: String) -> String? {
        let normalized = needle.precomposedStringWithCanonicalMapping
        guard normalized.unicodeScalars.count >= 3 else { return nil }
        for character in normalized {
            guard character.unicodeScalars.count == 1, let scalar = character.unicodeScalars.first,
                  scalar.value >= 0x20, scalar.value != 0x7F else { return nil }
            switch scalar.properties.generalCategory {
            case .nonspacingMark, .spacingMark, .enclosingMark: return nil
            default: continue
            }
        }
        return "\"" + normalized.replacingOccurrences(of: "\"", with: "\"\"") + "\""
    }

    /// The Recordings page closed: drop the lowercased copies; the next search builds them again.
    func releaseSearchKeys() {
        derived.releaseSearchKeys()
    }

    /// Stats of recordings that were deleted (by retention or by hand) or never saved (see `UsageStatRow`).
    private(set) var archivedUsageStats: [UsageStatRow] = [] {
        didSet { cachedUsageRows = nil }
    }

    /// Rows for Overview: saved recordings plus those retention already removed.
    /// An archived row is written before its recording is deleted, so a saved recording wins.
    /// Built once per change; a row's word count is reused while its text is unchanged.
    var usageStatRows: [UsageStatRow] {
        let own = recordings
        let archived = archivedUsageStats
        if let cachedUsageRows { return cachedUsageRows }
        let savedIDs = Set(own.map(\.id))
        if derived.statsCount > own.count { derived.prune(keeping: savedIDs) }
        let rows = own.map { UsageStatRow(recording: $0, textStats: derived.textStats(for: $0)) }
            + archived.filter { !savedIDs.contains($0.id) }
        cachedUsageRows = rows
        return rows
    }

    private let fileManager = FileManager.default
    private let appSupportDir: URL
    /// The folder with the library, notes and the queue journal.
    var appDirectory: URL { appSupportDir }
    private let recordingsDir: URL
    private let otherBuildDir: URL?
    /// The library index (`library.sqlite`); written only on `metadataWriteQueue` after the load.
    private let database: LibraryDatabase
    /// `recordings_metadata.json` of builds before SQLite, imported once at load.
    private let legacyMetadataURL: URL
    private let usageStatsArchiveURL: URL
    /// Read at launch and before changes, never written (LIB-5).
    private let journalV1: DeletionJournalFiles
    /// Every delete of this build writes these (LIB-5).
    private let journalV2: DeletionJournalFiles
    private let deletionRecoveryRemover: (URL) throws -> Void
    private let deletionCommitWriter: (RecordingDeletionRecovery, URL) -> Bool
    /// Tests: may stop a delete at a step (LIB-5 crash matrix). Nil in the app.
    private let deletionStepHook: ((DeletionStep) -> DeletionHookAction)?
    /// Tests: returns true to make the next synchronous index write fail.
    private let metadataWriteFails: () -> Bool
    private let usageStatsArchiveWriter: ([UsageStatRow], URL) -> Bool
    /// False when an existing archive could not be read nor moved aside: writing would destroy it.
    private var usageStatsArchiveWritable = true
    private let audioCompressor: (URL) async -> URL
    private let batchStorage: TranscriptionBatchStorage
    private let metadataWriteQueue: DispatchQueue
    /// Stored word counts in side tables (LIB-3); nil while `perfStoredWordCounts` is off.
    @ObservationIgnored private let derivedPipeline: LibraryDerivedPipeline?
    #if DEBUG
        /// Tests: the stored stats reached the cache.
        private(set) var storedStatsDelivered = false
    #endif

    init(
        baseDirectory: URL? = nil,
        batchStorage: TranscriptionBatchStorage? = nil,
        deletionRecoveryRemover: @escaping (URL) throws -> Void = {
            try FileManager.default.removeItem(at: $0)
        },
        deletionCommitWriter: ((RecordingDeletionRecovery, URL) -> Bool)? = nil,
        metadataWriteFails: (() -> Bool)? = nil,
        usageStatsArchiveWriter: (([UsageStatRow], URL) -> Bool)? = nil,
        audioCompressor: ((URL) async -> URL)? = nil,
        otherBuildDirectory: URL? = nil,
        derivedStore: ((URL) -> LibraryDerivedStoring?)? = nil,
        deletionStepHook: ((DeletionStep) -> DeletionHookAction)? = nil
    ) {
        let fm = FileManager.default
        let appDir = baseDirectory ?? Self.defaultAppDirectory
        appSupportDir = appDir
        otherBuildDir = otherBuildDirectory ?? (baseDirectory == nil ? Self.defaultOtherBuildDirectory : nil)
        self.batchStorage = batchStorage ?? .shared
        self.deletionRecoveryRemover = deletionRecoveryRemover
        self.deletionCommitWriter = deletionCommitWriter ?? Self.writeDeletionRecovery
        self.deletionStepHook = deletionStepHook
        self.metadataWriteFails = metadataWriteFails ?? { false }
        self.usageStatsArchiveWriter = usageStatsArchiveWriter ?? Self.writeUsageStatsArchive
        self.audioCompressor = audioCompressor ?? {
            await AudioCompressionService.compressToFLAC(wavURL: $0)
        }

        let recDir = appDir.appendingPathComponent("Recordings")
        try? fm.createDirectory(at: recDir, withIntermediateDirectories: true)
        recordingsDir = recDir

        try? fm.createDirectory(at: appDir, withIntermediateDirectories: true)
        let databaseURL = appDir.appendingPathComponent(LibraryDatabase.fileName)
        let libraryDatabase = LibraryDatabase(url: databaseURL)
        database = libraryDatabase
        let writeQueue = DispatchQueue(label: "ua.com.rmarinsky.diduny.recordings-metadata")
        metadataWriteQueue = writeQueue
        legacyMetadataURL = appDir.appendingPathComponent(LibraryDatabase.legacyFileName)
        usageStatsArchiveURL = appDir.appendingPathComponent("usage_stats_archive.json")
        journalV1 = .formatOne(in: appDir)
        journalV2 = .formatTwo(in: appDir)
        derivedPipeline = (derivedStore ?? { LibraryDerivedStore.fromSettings(url: $0) })(databaseURL).map {
            LibraryDerivedPipeline(store: $0, database: libraryDatabase, queue: writeQueue)
        }

        if let archived = Self.loadUsageStatsArchive(from: usageStatsArchiveURL) {
            archivedUsageStats = archived
        } else {
            usageStatsArchiveWritable = false
        }
        derivedPipeline?.onStats = { [weak self] seeded in
            DispatchQueue.main.async {
                MainActor.assumeIsolated { self?.seedStoredStats(seeded) }
            }
        }
        derivedPipeline?.onIndexed = { [weak self] revision in
            DispatchQueue.main.async {
                MainActor.assumeIsolated { self?.searchIndexCaughtUp(revision) }
            }
        }
        loadAndPrune()
        if hasLoadedLibrary { derivedPipeline?.start(revision: ownRevision) }
        reloadOtherBuildLibrary()
    }

    /// Stored counts (LIB-3) of rows still in memory; each is used only while the row's text equals the text
    /// it was counted from, the same rule as a computed count.
    private func seedStoredStats(_ seeded: [UUID: (text: String?, stats: UsageStatRow.TextStats)]) {
        let index = idIndex
        derived.seed(textStats: seeded.filter { index[$0.key] != nil })
        #if DEBUG
            storedStatsDelivered = true
        #endif
    }

    private func searchIndexCaughtUp(_ revision: Int) {
        searchIndexRevision = revision
        if searchIndexReader == nil {
            searchIndexReader = LibrarySearchIndexReader(url: appSupportDir.appendingPathComponent(LibraryDatabase.fileName))
        }
    }

    /// Tests: waits until the side tables caught up and the stored stats were handed to the cache.
    func drainDerivedForTests() {
        derivedPipeline?.drainForTests()
    }

    // MARK: - Other build's library (read-only)

    /// Production reads DEV's library and DEV reads production's; other builds (tests) read none.
    private nonisolated static var defaultOtherBuildDirectory: URL? {
        let otherID: String? = switch Bundle.main.bundleIdentifier {
        case "ua.com.rmarinsky.diduny": "ua.com.rmarinsky.diduny.dev"
        case "ua.com.rmarinsky.diduny.dev": "ua.com.rmarinsky.diduny"
        default: nil
        }
        guard let otherID else { return nil }
        return defaultAppDirectory.deletingLastPathComponent().appendingPathComponent(otherID)
    }

    /// Re-reads the other build's index (its `library.sqlite`, or the JSON of an older build).
    /// Only reads files; rows that fail to decode are skipped.
    func reloadOtherBuildLibrary() {
        guard let otherBuildDir else { return }
        Task.detached(priority: .utility) {
            let loaded = Self.readOtherBuildRecordings(in: otherBuildDir)
            await MainActor.run {
                guard loaded != self.otherBuildRecordings else { return }
                self.otherBuildRecordings = loaded
                self.otherBuildIDs = Set(loaded.map(\.id))
            }
        }
    }

    /// Live or unfinished rows are left out: the other build still owns them.
    nonisolated static func readOtherBuildRecordings(in directory: URL) -> [Recording] {
        let rows = (try? LibraryDatabase.readRecordings(in: directory)) ?? nil
        return (rows ?? []).filter { !$0.status.isInProgressCapture && $0.status != .processing }
    }

    // MARK: - Save (from Data — voice/translation)

    @discardableResult
    func saveRecording(
        id: UUID? = nil,
        audioData: Data,
        type: Recording.RecordingType,
        duration: TimeInterval,
        transcriptionText: String? = nil,
        sourceDevice: RecordingDeviceInfo? = nil,
        translationTargetLanguageCode: String? = nil,
        sourceFileName: String? = nil,
        sourceFileSizeBytes: Int64? = nil,
        remoteSource: RemoteMediaSourceMetadata? = nil,
        sourceCaptionArtifacts: [TranscriptArtifact]? = nil,
        generatedTranscriptProvenance: GeneratedTranscriptProvenance? = nil,
        transcriptSegments: [TimedTranscriptSegment]? = nil,
        createdAt: Date = Date(),
        recoverySource: RecoverySource? = nil,
        forceSave: Bool = false
    ) -> UUID? {
        guard allowsLibraryMutation() else { return nil }
        guard forceSave || shouldSaveRecording(type: type) else {
            // Retention "Never" skips the content, not the stats.
            _ = archiveUsageStats([UsageStatRow(
                id: id ?? UUID(), createdAt: createdAt, type: type, durationSeconds: duration,
                transcriptionText: transcriptionText,
                isYouTube: remoteSource?.provider == YouTubeRemoteMediaSource.provider
            )])
            return nil
        }

        let recordingID = id ?? UUID()
        let fileExtension = detectedAudioFileExtension(for: audioData)
        let fileName = "\(recordingID.uuidString).\(fileExtension)"
        let fileURL = recordingsDir.appendingPathComponent(fileName)

        do {
            try audioData.write(to: fileURL)
        } catch {
            Log.app.error("Failed to save recording audio: \(error.localizedDescription)")
            return nil
        }

        let status: Recording.ProcessingStatus = if transcriptionText != nil {
            type.usesTranslatedStatusWhenSavedWithText ? .translated : .transcribed
        } else {
            .unprocessed
        }
        let recording = Recording(
            id: recordingID,
            createdAt: createdAt,
            endedAt: createdAt.addingTimeInterval(duration),
            type: type,
            audioFileName: fileName,
            durationSeconds: duration,
            fileSizeBytes: Int64(audioData.count),
            status: status,
            transcriptionText: transcriptionText,
            processedAt: transcriptionText != nil ? Date() : nil,
            sourceDevice: sourceDevice,
            translationTargetLanguageCode: translationTargetLanguageCode,
            recoverySource: recoverySource,
            sourceFileName: sourceFileName,
            sourceFileSizeBytes: sourceFileSizeBytes,
            remoteSource: remoteSource,
            sourceCaptionArtifacts: sourceCaptionArtifacts,
            generatedTranscriptProvenance: generatedTranscriptProvenance,
            transcriptSegments: transcriptSegments
        )

        recordings.insert(recording, at: 0)
        if forceSave {
            guard saveMetadataSynchronously() else {
                recordings.removeAll { $0.id == recordingID }
                try? fileManager.removeItem(at: fileURL)
                return nil
            }
        } else {
            saveMetadata()
        }
        if !forceSave {
            pruneExpiredRecordingsIfEnabled()
        }
        Log.app.info("Recording saved: \(type.rawValue), \(audioData.count) bytes")
        return recordingID
    }

    // MARK: - Save (from URL — meetings, copies file)

    @discardableResult
    func saveRecording(
        id: UUID? = nil,
        audioURL: URL,
        type: Recording.RecordingType,
        duration: TimeInterval,
        transcriptionText: String? = nil,
        sourceDevice: RecordingDeviceInfo? = nil,
        translationTargetLanguageCode: String? = nil,
        sourceFileName: String? = nil,
        sourceFileSizeBytes: Int64? = nil,
        remoteSource: RemoteMediaSourceMetadata? = nil,
        sourceCaptionArtifacts: [TranscriptArtifact]? = nil,
        generatedTranscriptProvenance: GeneratedTranscriptProvenance? = nil,
        transcriptSegments: [TimedTranscriptSegment]? = nil,
        createdAt: Date = Date(),
        recoverySource: RecoverySource? = nil,
        forceSave: Bool = false
    ) -> UUID? {
        guard allowsLibraryMutation() else { return nil }
        guard forceSave || shouldSaveRecording(type: type) else {
            // Retention "Never" skips the content, not the stats.
            _ = archiveUsageStats([UsageStatRow(
                id: id ?? UUID(), createdAt: createdAt, type: type, durationSeconds: duration,
                transcriptionText: transcriptionText,
                isYouTube: remoteSource?.provider == YouTubeRemoteMediaSource.provider
            )])
            return nil
        }

        let recordingID = id ?? UUID()
        let ext = audioURL.pathExtension.isEmpty ? "wav" : audioURL.pathExtension
        let fileName = "\(recordingID.uuidString).\(ext)"
        let destURL = recordingsDir.appendingPathComponent(fileName)

        do {
            try fileManager.copyItem(at: audioURL, to: destURL)
        } catch {
            Log.app.error("Failed to copy recording file: \(error.localizedDescription)")
            return nil
        }

        let fileSize: Int64 = if let attrs = try? fileManager.attributesOfItem(atPath: destURL.path),
                                 let size = attrs[.size] as? Int64
        {
            size
        } else {
            0
        }

        let status: Recording.ProcessingStatus = if transcriptionText != nil {
            type.usesTranslatedStatusWhenSavedWithText ? .translated : .transcribed
        } else {
            .unprocessed
        }

        let recording = Recording(
            id: recordingID,
            createdAt: createdAt,
            endedAt: createdAt.addingTimeInterval(duration),
            type: type,
            audioFileName: fileName,
            durationSeconds: duration,
            fileSizeBytes: fileSize,
            status: status,
            transcriptionText: transcriptionText,
            processedAt: transcriptionText != nil ? Date() : nil,
            sourceDevice: sourceDevice,
            translationTargetLanguageCode: translationTargetLanguageCode,
            recoverySource: recoverySource,
            sourceFileName: sourceFileName,
            sourceFileSizeBytes: sourceFileSizeBytes,
            remoteSource: remoteSource,
            sourceCaptionArtifacts: sourceCaptionArtifacts,
            generatedTranscriptProvenance: generatedTranscriptProvenance,
            transcriptSegments: transcriptSegments
        )

        recordings.insert(recording, at: 0)
        if forceSave {
            guard saveMetadataSynchronously() else {
                recordings.removeAll { $0.id == recordingID }
                try? fileManager.removeItem(at: destURL)
                return nil
            }
        } else {
            saveMetadata()
        }
        if !forceSave {
            pruneExpiredRecordingsIfEnabled()
        }
        Log.app.info("Recording saved from file: \(type.rawValue), \(fileSize) bytes")
        return recordingID
    }

    // MARK: - Live meeting session (row from start)

    /// Creates a library row at meeting start. `id` must match the in-progress store UUID.
    /// Always force-saves so retention "Never" cannot skip recovery visibility.
    @discardableResult
    func beginMeetingRecording(
        id: UUID,
        type: Recording.RecordingType,
        createdAt: Date = Date(),
        sourceDevice: RecordingDeviceInfo? = nil,
        translationTargetLanguageCode: String? = nil
    ) -> UUID? {
        guard allowsLibraryMutation() else { return nil }
        guard type.isMeetingLike else {
            Log.app.error("beginMeetingRecording called with non-meeting type: \(type.rawValue)")
            return nil
        }

        if let index = position(of: id) {
            let previous = recordings[index]
            recordings[index].status = .recording
            recordings[index].endedAt = nil
            recordings[index].statusDetail = nil
            recordings[index].errorMessage = nil
            guard saveMetadataSynchronously() else {
                recordings[index] = previous
                return nil
            }
            return id
        }

        let recording = Recording(
            id: id,
            createdAt: createdAt,
            endedAt: nil,
            type: type,
            audioFileName: "",
            durationSeconds: 0,
            fileSizeBytes: 0,
            status: .recording,
            sourceDevice: sourceDevice,
            translationTargetLanguageCode: translationTargetLanguageCode
        )
        recordings.insert(recording, at: 0)
        guard saveMetadataSynchronously() else {
            recordings.removeAll { $0.id == id }
            return nil
        }
        Log.app.info("Meeting library row begun: \(id.uuidString)")
        return id
    }

    /// Attaches durable audio to an existing live/recovery row and advances status.
    @discardableResult
    func finalizeInProgressRecording(
        id: UUID,
        audioURL: URL,
        duration: TimeInterval,
        endedAt: Date,
        status: Recording.ProcessingStatus,
        recoverySource: RecoverySource? = nil,
        forceSave: Bool = true
    ) -> Bool {
        guard allowsLibraryMutation() else { return false }
        guard let index = position(of: id) else { return false }

        let ext = audioURL.pathExtension.isEmpty ? "wav" : audioURL.pathExtension
        let fileName = "\(id.uuidString).\(ext)"
        let destURL = recordingsDir.appendingPathComponent(fileName)

        do {
            if fileManager.fileExists(atPath: destURL.path) {
                try fileManager.removeItem(at: destURL)
            }
            try fileManager.copyItem(at: audioURL, to: destURL)
        } catch {
            Log.app.error("Failed to finalize recording audio: \(error.localizedDescription)")
            return false
        }

        let fileSize: Int64 = if let attrs = try? fileManager.attributesOfItem(atPath: destURL.path),
                                 let size = attrs[.size] as? Int64
        {
            size
        } else {
            0
        }

        let previous = recordings[index]
        recordings[index] = Recording(
            id: previous.id,
            createdAt: previous.createdAt,
            endedAt: endedAt,
            type: previous.type,
            audioFileName: fileName,
            durationSeconds: duration,
            fileSizeBytes: fileSize,
            status: status,
            transcriptionText: previous.transcriptionText,
            errorMessage: nil,
            statusDetail: nil,
            processedAt: previous.processedAt,
            chapters: previous.chapters,
            sourceDevice: previous.sourceDevice,
            translationTargetLanguageCode: previous.translationTargetLanguageCode,
            recoverySource: recoverySource ?? previous.recoverySource,
            sourceFileName: previous.sourceFileName,
            sourceFileSizeBytes: previous.sourceFileSizeBytes,
            remoteSource: previous.remoteSource,
            sourceCaptionArtifacts: previous.sourceCaptionArtifacts,
            generatedTranscriptProvenance: previous.generatedTranscriptProvenance,
            transcriptSegments: previous.transcriptSegments,
            title: previous.title,
            description: previous.description,
            transcriptHistory: previous.transcriptHistory,
            trimRange: previous.trimRange,
            calendarMeeting: previous.calendarMeeting,
            calendarCandidates: previous.calendarCandidates,
            calendarLinkDeclined: previous.calendarLinkDeclined,
            project: previous.project,
            tags: previous.tags,
            people: previous.people,
            speakerNames: previous.speakerNames
        )

        if forceSave {
            guard saveMetadataSynchronously() else {
                recordings[index] = previous
                try? fileManager.removeItem(at: destURL)
                return false
            }
        } else {
            saveMetadata()
        }
        Log.app.info("Meeting library row finalized: \(id.uuidString), status=\(status.rawValue)")
        return true
    }

    @discardableResult
    func markNeedsRecovery(
        id: UUID,
        endedAt: Date = Date(),
        durationSeconds: TimeInterval? = nil,
        recoverySource: RecoverySource = .orphanedSession
    ) -> Bool {
        guard allowsLibraryMutation() else { return false }
        guard let index = position(of: id) else { return false }
        let previous = recordings[index]
        recordings[index].status = .needsRecovery
        recordings[index].endedAt = endedAt
        recordings[index].recoverySource = previous.recoverySource ?? recoverySource
        recordings[index].statusDetail = nil
        if let durationSeconds {
            // durationSeconds is `let` — rebuild via finalize-style memberwise if needed.
            // Use a full reconstruct to update duration.
            recordings[index] = Recording(
                id: previous.id,
                createdAt: previous.createdAt,
                endedAt: endedAt,
                type: previous.type,
                audioFileName: previous.audioFileName,
                durationSeconds: durationSeconds,
                fileSizeBytes: previous.fileSizeBytes,
                status: .needsRecovery,
                transcriptionText: previous.transcriptionText,
                errorMessage: previous.errorMessage,
                statusDetail: nil,
                processedAt: previous.processedAt,
                chapters: previous.chapters,
                sourceDevice: previous.sourceDevice,
                translationTargetLanguageCode: previous.translationTargetLanguageCode,
                recoverySource: previous.recoverySource ?? recoverySource,
                sourceFileName: previous.sourceFileName,
                sourceFileSizeBytes: previous.sourceFileSizeBytes,
                remoteSource: previous.remoteSource,
                sourceCaptionArtifacts: previous.sourceCaptionArtifacts,
                generatedTranscriptProvenance: previous.generatedTranscriptProvenance,
                transcriptSegments: previous.transcriptSegments,
                title: previous.title,
                description: previous.description,
                transcriptHistory: previous.transcriptHistory,
                trimRange: previous.trimRange,
            calendarMeeting: previous.calendarMeeting,
            calendarCandidates: previous.calendarCandidates,
            calendarLinkDeclined: previous.calendarLinkDeclined,
            project: previous.project,
            tags: previous.tags,
            people: previous.people,
            speakerNames: previous.speakerNames
            )
        }
        guard saveMetadataSynchronously(changed: id) else {
            recordings[index] = previous
            return false
        }
        return true
    }

    func updateStatusDetail(id: UUID, detail: String?) {
        guard allowsLibraryMutation() else { return }
        guard let index = position(of: id) else { return }
        recordings[index].statusDetail = detail
        saveMetadata(changed: id)
    }

    func hasPlayableAudio(for recording: Recording) -> Bool {
        guard recording.hasAttachedAudio else { return false }
        return fileManager.fileExists(atPath: audioFileURL(for: recording).path)
    }

    // MARK: - Delete

    @discardableResult
    func deleteRecording(_ recording: Recording) -> Bool {
        deleteRecordings(Set([recording.id]))
    }

    @discardableResult
    func deleteCancelledInProgressRecording(_ recording: Recording) -> Bool {
        deleteStoredRecordings(Set([recording.id]), allowInProgressCapture: true) {
            try batchStorage.removeRecordingReferences(
                Set([recording.id]),
                allowDuringRecordingRecovery: true,
                deferDownloadedArtifactRemoval: true
            )
        }
    }

    /// Deleting removes the content; the recording's numbers stay in Overview (`UsageStatRow`).
    @discardableResult
    func deleteRecordings(_ ids: Set<UUID>) -> Bool {
        guard !ids.isEmpty else { return true }
        // Archived first: a crash after the delete commits must not lose the numbers.
        // Word counts come from the cache when the text is unchanged (LIB-0).
        guard archiveUsageStats(recordings.filter { ids.contains($0.id) }
            .map { UsageStatRow(recording: $0, textStats: derived.textStats(for: $0)) }) else {
            return false
        }
        return deleteStoredRecordings(ids) {
            try batchStorage.removeRecordingReferences(
                ids,
                allowDuringRecordingRecovery: true,
                deferDownloadedArtifactRemoval: true
            )
        }
    }

    @discardableResult
    func deleteBatch(_ batch: TranscriptionBatch) -> Bool {
        guard archiveUsageStats(recordings.filter { batch.recordingIDs.contains($0.id) }.map(UsageStatRow.init(recording:))) else {
            return false
        }
        return deleteStoredRecordings(Set(batch.recordingIDs)) {
            try batchStorage.delete(
                batchID: batch.id,
                allowDuringRecordingRecovery: true,
                deferDownloadedArtifactRemoval: true
            ).removedItems
        }
    }

    private func deleteStoredRecordings(
        _ ids: Set<UUID>,
        allowInProgressCapture: Bool = false,
        updateBatchMetadata: () throws -> [BatchTranscriptionItem]
    ) -> Bool {
        for journal in [journalV1, journalV2] where fileManager.fileExists(atPath: journal.commit.path) {
            _ = finishCommittedDeletion(journal)
            guard !fileManager.fileExists(atPath: journal.commit.path) else { return false }
        }
        guard allowsLibraryMutation() else { return false }
        // A format 1 cleanup list an older build left (no format 1 delete pending) is retried, as each commit did.
        retryIdleCleanup(journalV1)
        let previousRecordings = recordings
        let previousBatches = batchStorage.batches
        let targets = recordings.filter { ids.contains($0.id) }
        guard allowInProgressCapture || !targets.contains(where: { $0.status == .recording }) else {
            return false
        }
        let stagedAudioFiles = targets.flatMap { recording -> [RecordingDeletionStagedFile] in
            var originals: [URL] = []
            if recording.hasAttachedAudio {
                originals.append(recordingsDir.appendingPathComponent(recording.audioFileName))
            }
            if let tracks = tracksFileURL(for: recording.id) {
                originals.append(tracks)
            }
            return originals
                .filter { fileManager.fileExists(atPath: $0.path) }
                .map { original in
                    RecordingDeletionStagedFile(
                        originalPath: original.path,
                        stagedPath: recordingsDir.appendingPathComponent(
                            ".\(original.lastPathComponent).deleting-\(UUID().uuidString)"
                        ).path
                    )
                }
        }
        let inProgressDirectory = appSupportDir.appendingPathComponent("InProgressRecordings")
        let stagedInProgressDirectories = targets.compactMap { recording -> RecordingDeletionStagedFile? in
            guard recording.status.isInProgressCapture else { return nil }
            let original = inProgressDirectory.appendingPathComponent(recording.id.uuidString)
            guard fileManager.fileExists(atPath: original.path) else { return nil }
            return RecordingDeletionStagedFile(
                originalPath: original.path,
                stagedPath: inProgressDirectory.appendingPathComponent(
                    ".\(recording.id.uuidString).deleting-\(UUID().uuidString)"
                ).path
            )
        }
        let stagedFiles = stagedAudioFiles + stagedInProgressDirectories
        // Format 2 (LIB-5): the deleted rows and the order, not the whole library with every transcript.
        let recovery = RecordingDeletionRecovery(
            recordings: [],
            batches: previousBatches,
            stagedFiles: stagedFiles,
            format: 2,
            deletedRecordings: targets,
            orderedIDs: previousRecordings.map(\.id)
        )

        guard Self.writeDeletionRecovery(recovery, to: journalV2.recovery) else {
            return false
        }
        if stops(at: .recoveryWritten) { return false }

        func finishRollback(_ restored: Bool) {
            guard restored,
                  Self.writeDeletionRecovery(
                      Self.appliedRollback(recovery),
                      to: journalV2.recovery
                  )
            else { return }
            try? deletionRecoveryRemover(journalV2.recovery)
        }

        func restoreStagedFiles() -> Bool {
            for file in stagedFiles.reversed() where fileManager.fileExists(atPath: file.stagedPath) {
                do {
                    try fileManager.moveItem(
                        at: URL(fileURLWithPath: file.stagedPath),
                        to: URL(fileURLWithPath: file.originalPath)
                    )
                } catch {
                    Log.app.error("Failed to restore staged recording file: \(error.localizedDescription)")
                }
            }
            return stagedFiles.allSatisfy {
                fileManager.fileExists(atPath: $0.originalPath)
                    && !fileManager.fileExists(atPath: $0.stagedPath)
            }
        }

        do {
            for (index, file) in stagedFiles.enumerated() {
                try fileManager.moveItem(
                    at: URL(fileURLWithPath: file.originalPath),
                    to: URL(fileURLWithPath: file.stagedPath)
                )
                if stops(at: .fileStaged(index)) { return false }
            }
        } catch {
            finishRollback(restoreStagedFiles())
            Log.app.error("Failed to stage recording deletion: \(error.localizedDescription)")
            return false
        }

        guard stagedFiles.isEmpty || writeDeletionCleanup(stagedFiles.map(\.stagedPath), journal: journalV2) else {
            finishRollback(restoreStagedFiles())
            return false
        }
        if stops(at: .cleanupWritten) { return false }

        recordings.removeAll { ids.contains($0.id) }
        guard saveMetadataSynchronously() else {
            recordings = previousRecordings
            let restoredMetadata = saveMetadataSynchronously()
            let restoredFiles = restoreStagedFiles()
            finishRollback(restoredMetadata && restoredFiles)
            return false
        }
        if stops(at: .rowsSynced) { return false }

        let deferredBatchArtifacts: [BatchTranscriptionItem]
        do {
            deferredBatchArtifacts = try updateBatchMetadata()
        } catch {
            recordings = previousRecordings
            let restoredMetadata = saveMetadataSynchronously()
            let restoredBatches = (try? batchStorage.restoreSnapshot(previousBatches)) != nil
            let restoredFiles = restoreStagedFiles()
            let restored = restoredMetadata && restoredBatches && restoredFiles
            finishRollback(restored)
            if !restored {
                Log.app.error("Failed to restore recording deletion transaction")
            }
            Log.app.error("Failed to update transcription batches during deletion: \(error.localizedDescription)")
            return false
        }
        if stops(at: .batchesUpdated) { return false }

        // The commit needs no rows: it only lists what to remove.
        let committedRecovery = RecordingDeletionRecovery(
            recordings: [],
            stagedFiles: recovery.stagedFiles,
            deferredBatchArtifactPaths: Array(Set(deferredBatchArtifacts.compactMap {
                $0.downloadedAudioURL?.standardizedFileURL.path
            })).sorted(),
            format: 2
        )
        guard deletionCommitWriter(committedRecovery, journalV2.commit) else {
            recordings = previousRecordings
            let restoredMetadata = saveMetadataSynchronously()
            let restoredBatches = (try? batchStorage.restoreSnapshot(previousBatches)) != nil
            let restoredFiles = restoreStagedFiles()
            let restored = restoredMetadata && restoredBatches && restoredFiles
            finishRollback(restored)
            if !restored {
                Log.app.error("Failed to restore recording deletion transaction")
            }
            return false
        }
        if stops(at: .commitWritten) { return false }
        _ = finishCommittedDeletion(journalV2, duringDelete: true)
        return true
    }

    /// Tests: true when the hook stops the delete at `step` (LIB-5 crash matrix); always false in the app.
    private func stops(at step: DeletionStep) -> Bool {
        deletionStepHook?(step) == .crash
    }

    func pruneExpiredRecordings(now: Date = Date()) {
        guard allowsLibraryMutation() else { return }
        let expiredIds = Set(recordings.compactMap { recording -> UUID? in
            // Never auto-prune live or recovery rows.
            if recording.status.isInProgressCapture { return nil }
            let policy = SettingsStorage.shared.historyRetentionPolicy(for: recording.type)
            guard let cutoff = policy.expirationCutoff(now: now),
                  recording.createdAt <= cutoff
            else {
                return nil
            }
            return recording.id
        })

        guard !expiredIds.isEmpty else { return }
        guard deleteRecordings(expiredIds) else { return }
        Log.app.info("Pruned \(expiredIds.count) expired recording entries")
    }

    /// Persists the rows; a delete goes ahead only when this returns true, so stats are never lost.
    /// Internal (not private) only so tests can upsert directly (LIB-3).
    @discardableResult
    func archiveUsageStats(_ rows: [UsageStatRow]) -> Bool {
        // Upsert: a row archived by an earlier, refused delete is replaced with current values.
        var updated = archivedUsageStats
        // One index instead of a scan per row (LIB-3); the first row of an id wins, as `firstIndex` did.
        var indexByID = Dictionary(updated.enumerated().map { ($1.id, $0) }, uniquingKeysWith: { first, _ in first })
        for row in rows {
            if let index = indexByID[row.id] {
                updated[index] = row
            } else {
                indexByID[row.id] = updated.count
                updated.append(row)
            }
        }
        guard updated != archivedUsageStats else { return true }
        guard usageStatsArchiveWritable, usageStatsArchiveWriter(updated, usageStatsArchiveURL) else {
            Log.app.error("Usage stats archive not saved; keeping the recordings")
            return false
        }
        archivedUsageStats = updated
        return true
    }

    private nonisolated static func writeUsageStatsArchive(_ rows: [UsageStatRow], to url: URL) -> Bool {
        do {
            let encoder = JSONEncoder()
            encoder.dateEncodingStrategy = .iso8601
            try encoder.encode(rows).write(to: url, options: .atomic)
            return true
        } catch {
            Log.app.error("Failed to save usage stats archive: \(error.localizedDescription)")
            return false
        }
    }

    /// nil when an existing archive is unreadable and could not be moved aside.
    private static func loadUsageStatsArchive(from url: URL) -> [UsageStatRow]? {
        guard FileManager.default.fileExists(atPath: url.path) else { return [] }
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        if let data = try? Data(contentsOf: url), let rows = try? decoder.decode([UsageStatRow].self, from: data) {
            return rows
        }
        // Keep an unreadable archive instead of overwriting it with the next write.
        let aside = url.deletingPathExtension().appendingPathExtension("unreadable-\(Int(Date().timeIntervalSince1970)).json")
        do {
            try FileManager.default.moveItem(at: url, to: aside)
            Log.app.error("Usage stats archive was unreadable; moved it to \(aside.lastPathComponent)")
            return []
        } catch {
            Log.app.error("Usage stats archive is unreadable and could not be moved aside; not writing it")
            return nil
        }
    }

    // MARK: - Update

    /// An existing association cannot be silently replaced by another meeting.
    @discardableResult
    func linkCalendarMeeting(id: UUID, meeting: CalendarMeeting?) -> Bool {
        guard allowsLibraryMutation(), let index = position(of: id),
              recordings[index].type.isMeetingLike else { return false }
        let previous = recordings[index]
        guard meeting == nil || previous.calendarMeeting == nil || previous.calendarMeeting?.reminderKey == meeting?.reminderKey else { return false }
        recordings[index].calendarMeeting = meeting
        recordings[index].calendarCandidates = nil
        // Unlinking means "no calendar event": automatic linking must not undo it.
        recordings[index].calendarLinkDeclined = meeting == nil ? true : nil
        guard saveMetadataSynchronously(changed: id) else { recordings[index] = previous; return false }
        return true
    }

    /// Saves automatic calendar matches. A recording the person linked, unlinked or is still
    /// recording is left alone.
    @discardableResult
    func applyCalendarMatches(_ matches: [UUID: CalendarRecordingMatch]) -> Bool {
        guard allowsLibraryMutation() else { return false }
        let previous = recordings
        var changed = false
        // Built once: the loop only assigns fields, it never adds or removes rows.
        let positions = idIndex
        for (id, match) in matches {
            guard let index = positions[id], recordings[index].type.isMeetingLike,
                  recordings[index].calendarMeeting == nil, recordings[index].calendarLinkDeclined != true else { continue }
            switch match {
            case .none:
                continue
            case let .linked(meeting):
                recordings[index].calendarMeeting = meeting
                recordings[index].calendarCandidates = nil
            case let .ambiguous(candidates):
                guard recordings[index].calendarCandidates != candidates else { continue }
                recordings[index].calendarCandidates = candidates
            }
            changed = true
        }
        guard changed else { return true }
        guard saveMetadataSynchronously() else { recordings = previous; return false }
        return true
    }

    /// The person's choice: link this event, or (nil) keep the recording without one.
    @discardableResult
    func chooseCalendarMeeting(id: UUID, meeting: CalendarMeeting?) -> Bool {
        guard allowsLibraryMutation(), let index = position(of: id),
              recordings[index].type.isMeetingLike else { return false }
        let previous = recordings[index]
        recordings[index].calendarMeeting = meeting
        recordings[index].calendarCandidates = nil
        recordings[index].calendarLinkDeclined = meeting == nil ? true : nil
        guard saveMetadataSynchronously(changed: id) else { recordings[index] = previous; return false }
        return true
    }

    /// A recording's calendar link as a whole, so attach and detach on the Recordings day can be undone exactly.
    struct CalendarLinkState: Equatable {
        var meeting: CalendarMeeting?
        var candidates: [CalendarMeeting]?
        var declined: Bool?
    }

    func calendarLinkState(id: UUID) -> CalendarLinkState? {
        self.recording(id: id).map {
            CalendarLinkState(meeting: $0.calendarMeeting, candidates: $0.calendarCandidates, declined: $0.calendarLinkDeclined)
        }
    }

    /// Attach, detach or undo from the Recordings day. Unlike `chooseCalendarMeeting`, voice notes may attach;
    /// imported files never. Automatic matching (`applyCalendarMatches`) still touches meetings only.
    @discardableResult
    func setCalendarLink(id: UUID, _ state: CalendarLinkState) -> Bool {
        guard allowsLibraryMutation(), let index = position(of: id),
              recordings[index].type.canAttachCalendarEvent else { return false }
        let previous = recordings[index]
        recordings[index].calendarMeeting = state.meeting
        recordings[index].calendarCandidates = state.candidates
        recordings[index].calendarLinkDeclined = state.declined
        guard saveMetadataSynchronously(changed: id) else { recordings[index] = previous; return false }
        return true
    }

    /// Events found by "Find calendar event" for the person to choose from.
    @discardableResult
    func setCalendarCandidates(id: UUID, candidates: [CalendarMeeting]) -> Bool {
        guard allowsLibraryMutation(), let index = position(of: id),
              recordings[index].type.isMeetingLike else { return false }
        let previous = recordings[index]
        recordings[index].calendarCandidates = candidates.isEmpty ? nil : candidates
        guard saveMetadataSynchronously(changed: id) else { recordings[index] = previous; return false }
        return true
    }

    @discardableResult
    func updateDetails(id: UUID, title: String, description: String) -> Bool {
        guard allowsLibraryMutation() else { return false }
        guard let index = position(of: id) else { return false }
        let previous = recordings[index]
        let trimmedTitle = title.trimmingCharacters(in: .whitespacesAndNewlines)
        let trimmedDescription = description.trimmingCharacters(in: .whitespacesAndNewlines)
        recordings[index].title = trimmedTitle.isEmpty ? nil : trimmedTitle
        recordings[index].description = trimmedDescription.isEmpty ? nil : trimmedDescription
        guard saveMetadataSynchronously(changed: id) else {
            recordings[index] = previous
            return false
        }
        return true
    }

    /// Project, tags, linked people and speaker names. Values are trimmed, empty ones dropped,
    /// repeats removed (case-insensitive); an empty list is stored as nil.
    @discardableResult
    func updateOrganization(id: UUID, _ change: (inout Recording) -> Void) -> Bool {
        guard allowsLibraryMutation() else { return false }
        guard let index = position(of: id) else { return false }
        let previous = recordings[index]
        change(&recordings[index])
        recordings[index].project = recordings[index].project?.trimmingCharacters(in: .whitespacesAndNewlines).nilIfBlank
        recordings[index].tags = Self.cleanNames(recordings[index].tags)
        recordings[index].people = Self.cleanNames(recordings[index].people)
        let speakers = (recordings[index].speakerNames ?? [:])
            .mapValues { $0.trimmingCharacters(in: .whitespacesAndNewlines) }.filter { !$0.value.isEmpty }
        recordings[index].speakerNames = speakers.isEmpty ? nil : speakers
        guard recordings[index] != previous else { return true }
        guard saveMetadataSynchronously(changed: id) else {
            recordings[index] = previous
            return false
        }
        return true
    }

    nonisolated static func cleanNames(_ names: [String]?) -> [String]? {
        var seen = Set<String>()
        let cleaned = (names ?? []).map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty && seen.insert($0.lowercased()).inserted }
        return cleaned.isEmpty ? nil : cleaned
    }

    /// Persists only the selection. Failed writes restore the visible metadata.
    @discardableResult
    func updateTrimRange(id: UUID, range: AudioTrimRange?) -> Bool {
        guard allowsLibraryMutation(),
              let index = position(of: id),
              recordings[index].canTrimAudio
        else { return false }
        let previous = recordings[index]
        guard range?.isValid(for: previous.durationSeconds) ?? true else { return false }
        let normalizedRange: AudioTrimRange? = if let range,
            range.startSeconds == 0 && range.endSeconds == previous.durationSeconds {
            nil
        } else { range }
        if previous.trimRange == normalizedRange { return true }
        // Materialize a legacy scalar transcript before changing its source selection.
        recordings[index].transcriptHistory = previous.resolvedTranscriptHistory
        recordings[index].trimRange = normalizedRange
        guard saveMetadataSynchronously(changed: id) else {
            recordings[index] = previous
            return false
        }
        return true
    }

    func updateRecording(
        id: UUID,
        status: Recording.ProcessingStatus,
        text: String? = nil,
        error: String? = nil,
        translationTargetLanguageCode: String? = nil
    ) {
        guard allowsLibraryMutation() else { return }
        guard let index = position(of: id) else { return }
        recordings[index].status = status
        recordings[index].transcriptionText = text ?? recordings[index].transcriptionText
        recordings[index].errorMessage = error
        if let translationTargetLanguageCode {
            recordings[index].translationTargetLanguageCode = translationTargetLanguageCode
        }
        if status == .transcribed || status == .translated {
            recordings[index].processedAt = Date()
        }
        saveMetadata(changed: id)
    }

    func updateRemoteArtifacts(
        id: UUID,
        remoteSource: RemoteMediaSourceMetadata? = nil,
        sourceCaptionArtifacts: [TranscriptArtifact]? = nil,
        generatedTranscriptProvenance: GeneratedTranscriptProvenance? = nil
    ) {
        guard allowsLibraryMutation() else { return }
        guard let index = position(of: id) else { return }
        if let remoteSource {
            recordings[index].remoteSource = remoteSource
        }
        if let sourceCaptionArtifacts {
            recordings[index].sourceCaptionArtifacts = sourceCaptionArtifacts
        }
        if let generatedTranscriptProvenance {
            recordings[index].generatedTranscriptProvenance = generatedTranscriptProvenance
        }
        saveMetadata(changed: id)
    }

    func completeTranscription(
        id: UUID,
        status: Recording.ProcessingStatus,
        text: String,
        segments: [TimedTranscriptSegment]?,
        translationTargetLanguageCode: String? = nil,
        generatedTranscriptProvenance: GeneratedTranscriptProvenance? = nil,
        kind: TranscriptVersion.Kind,
        provider: String? = nil,
        modelIdentifier: String? = nil,
        sourceLanguageCode: String? = nil,
        engine: String? = nil
    ) {
        guard allowsLibraryMutation() else { return }
        guard let index = position(of: id) else { return }
        let previous = recordings[index]
        let completedAt = Date()
        let version = TranscriptVersion(
            createdAt: completedAt,
            kind: kind,
            provider: provider,
            modelIdentifier: modelIdentifier,
            sourceLanguageCode: sourceLanguageCode,
            targetLanguageCode: translationTargetLanguageCode,
            text: text,
            segments: segments,
            provenance: generatedTranscriptProvenance,
            sourceTrimRange: previous.trimRange
        )
        recordings[index].transcriptHistory = recordings[index].resolvedTranscriptHistory + [version]
        recordings[index].status = status
        recordings[index].transcriptionText = text
        recordings[index].errorMessage = nil
        recordings[index].processedAt = completedAt
        recordings[index].transcriptSegments = segments
        recordings[index].translationTargetLanguageCode = translationTargetLanguageCode
        recordings[index].generatedTranscriptProvenance = generatedTranscriptProvenance
        if !saveMetadataSynchronously(changed: id) {
            recordings[index] = previous
            return
        }
        // Automatic notes start now instead of at the next minute's check.
        NotificationCenter.default.post(name: .recordingTranscriptCompleted, object: self, userInfo: ["id": id])
        if self === RecordingsLibraryStorage.shared, let provider, ["local", "cloud"].contains(provider) {
            let scenario = kind == .translation ? "translation" : previous.type == .meeting ? "meeting" : previous.type == .fileTranscription ? "file" : "dictation"
            Task { await AnalyticsService.shared.record(duration: previous.effectiveDurationSeconds, mode: provider,
                                                        scenario: scenario, engine: engine) }
        }
    }

    func optimizeStoredRecordingIfNeeded(id: UUID) async -> URL? {
        guard allowsLibraryMutation() else { return nil }
        guard let recording = self.recording(id: id) else { return nil }
        let sourceURL = audioFileURL(for: recording)
        guard fileManager.fileExists(atPath: sourceURL.path) else { return nil }

        let detectedExtension = detectedAudioFileExtension(for: sourceURL)

        if detectedExtension == "flac", sourceURL.pathExtension.lowercased() != "flac" {
            let normalizedURL = sourceURL.deletingPathExtension().appendingPathExtension("flac")
            return replaceStoredAudioFile(
                id: id,
                from: sourceURL,
                to: normalizedURL,
                moveOnly: true
            )
        }

        guard detectedExtension == "wav" else {
            return sourceURL
        }

        let compressedURL = await audioCompressor(sourceURL)
        guard compressedURL != sourceURL else {
            return sourceURL
        }

        return replaceStoredAudioFile(
            id: id,
            from: sourceURL,
            to: compressedURL,
            moveOnly: false
        )
    }

    // MARK: - Compact stored audio

    /// Lossless files that are re-encoded once the recording is processed.
    nonisolated static let compactableAudioExtensions: Set<String> = ["wav", "flac"]

    private nonisolated static func isProcessed(_ recording: Recording) -> Bool {
        (recording.status == .transcribed || recording.status == .translated) && recording.hasAttachedAudio
    }

    /// This build's processed recordings that still keep more than one small file: WAV or FLAC
    /// audio, a meeting's 2-channel copy, or the old file left next to a new `.m4a` by a crash.
    /// Newest first. One directory listing, no file reads.
    func compactionCandidates() -> [UUID] {
        let names = Set((try? fileManager.contentsOfDirectory(atPath: recordingsDir.path)) ?? [])
        return recordings.filter { recording in
            guard Self.isProcessed(recording), names.contains(recording.audioFileName) else { return false }
            let id = recording.id.uuidString
            let ext = (recording.audioFileName as NSString).pathExtension.lowercased()
            return Self.compactableAudioExtensions.contains(ext)
                || names.contains("\(id).tracks.flac") || names.contains("\(id).tracks.wav")
                || (recording.audioFileName == "\(id).m4a" && (names.contains("\(id).wav") || names.contains("\(id).flac")))
        }.map(\.id)
    }

    /// Leaves one small file for a processed recording of this build:
    /// 1. removes a meeting's 2-channel copy (`*.tracks.*`): it served speaker labels, which are done;
    /// 2. re-encodes WAV or FLAC to AAC `.m4a` (`AudioCompressionService.libraryAACArguments`), checks the
    ///    new file is as long as the old one, points the row at it (written to the index at once), and only
    ///    then removes the old file. When anything fails, or `shouldContinue` says stop, the old file stays.
    @discardableResult
    func compactStoredAudio(
        id: UUID,
        watchdogInterval: Duration = .seconds(1),
        shouldContinue: @escaping @MainActor () -> Bool = { true }
    ) async -> AudioCompactionOutcome {
        guard allowsLibraryMutation(),
              let recording = self.recording(id: id), Self.isProcessed(recording)
        else { return .failed }
        let source = recordingsDir.appendingPathComponent(recording.audioFileName)
        guard fileManager.fileExists(atPath: source.path) else { return .failed }

        for ext in ["flac", "wav"] {
            let tracks = recordingsDir.appendingPathComponent("\(id.uuidString).tracks.\(ext)")
            if fileManager.fileExists(atPath: tracks.path) { try? fileManager.removeItem(at: tracks) }
        }

        let target = recordingsDir.appendingPathComponent("\(id.uuidString).m4a")
        guard Self.compactableAudioExtensions.contains(source.pathExtension.lowercased()) else {
            // A crash after the switch leaves the old file next to the new one.
            if recording.audioFileName == target.lastPathComponent {
                for ext in Self.compactableAudioExtensions {
                    try? fileManager.removeItem(at: recordingsDir.appendingPathComponent("\(id.uuidString).\(ext)"))
                }
            }
            return .done
        }

        let temporary = recordingsDir.appendingPathComponent(".\(id.uuidString).compacting.m4a")
        try? fileManager.removeItem(at: temporary)
        do {
            try await AudioCompressionService.convertToLibraryAAC(
                input: source, output: temporary, shouldContinue: shouldContinue, watchdogInterval: watchdogInterval
            )
            let sameLength = await Task.detached(priority: .background) {
                Self.haveSameDuration(source, temporary)
            }.value
            guard sameLength else { throw CocoaError(.fileReadCorruptFile) }
        } catch AudioCompressionService.CompressionError.stoppedBecauseWorkStarted {
            try? fileManager.removeItem(at: temporary)
            return .deferred
        } catch {
            try? fileManager.removeItem(at: temporary)
            if !(await shouldContinue()) { return .deferred }
            Log.app.warning("Recording \(id, privacy: .public) not compacted; the original stays: \(String(describing: error))")
            return .failed
        }

        // The row may have changed while the encoder ran: re-transcribed, trimmed or deleted.
        guard shouldContinue() else {
            try? fileManager.removeItem(at: temporary)
            return .deferred
        }
        guard allowsLibraryMutation(),
              let index = position(of: id),
              recordings[index].audioFileName == recording.audioFileName, Self.isProcessed(recordings[index])
        else {
            try? fileManager.removeItem(at: temporary)
            return .failed
        }
        let previous = recordings[index]
        do {
            if fileManager.fileExists(atPath: target.path) { try fileManager.removeItem(at: target) }
            try fileManager.moveItem(at: temporary, to: target)
        } catch {
            try? fileManager.removeItem(at: temporary)
            Log.app.warning("Compacted audio not kept: \(error.localizedDescription)")
            return .failed
        }
        recordings[index].audioFileName = target.lastPathComponent
        recordings[index].fileSizeBytes = (try? fileManager.attributesOfItem(atPath: target.path)[.size] as? Int64) ?? 0
        guard saveMetadataSynchronously(changed: id) else {
            recordings[index] = previous
            try? fileManager.removeItem(at: target)
            return .failed
        }
        try? fileManager.removeItem(at: source)
        Log.app.info(
            "Recording \(id, privacy: .public) compacted: \(previous.fileSizeBytes, privacy: .public) → \(self.recordings[index].fileSizeBytes, privacy: .public) bytes"
        )
        return .done
    }

    /// Both files open and last as long, give or take half a second (AAC frames, resampling).
    private nonisolated static func haveSameDuration(_ first: URL, _ second: URL) -> Bool {
        func seconds(_ url: URL) -> Double? {
            guard let file = try? AVAudioFile(forReading: url), file.fileFormat.sampleRate > 0 else { return nil }
            return Double(file.length) / file.fileFormat.sampleRate
        }
        guard let a = seconds(first), let b = seconds(second), a > 0 else { return false }
        return abs(a - b) <= 0.5
    }

    // MARK: - Audio File Access

    func audioFileURL(for recording: Recording) -> URL {
        recordingsDirectory(for: recording.id).appendingPathComponent(recording.audioFileName)
    }

    private func recordingsDirectory(for id: UUID) -> URL {
        if isOtherBuildRecording(id), let otherBuildDir {
            return otherBuildDir.appendingPathComponent("Recordings")
        }
        return recordingsDir
    }

    // MARK: - Meeting Tracks (speaker labels)

    /// The meeting's 2-channel file (channel 1 mic, channel 2 system), if one was kept.
    func tracksFileURL(for id: UUID) -> URL? {
        ["flac", "wav"]
            .map { recordingsDirectory(for: id).appendingPathComponent("\(id.uuidString).tracks.\($0)") }
            .first { fileManager.fileExists(atPath: $0.path) }
    }

    /// Attaches the 2-channel file left in a meeting's in-progress directory, if any.
    func attachInProgressTracks(from inProgressRecordingId: UUID?, to id: UUID) async {
        guard let inProgressRecordingId,
              let store = try? InProgressRecordingStore.sharedStore(),
              let directory = await store.existingDirectoryURL(for: inProgressRecordingId)
        else { return }
        await attachTracks(
            from: directory.appendingPathComponent(MeetingRecorderService.tracksFilename),
            to: id
        )
    }

    /// Moves a finished 2-channel file from the in-progress directory into the library, compressed.
    /// Best effort: without it the meeting gets voice-only speaker labels.
    func attachTracks(from wavURL: URL, to id: UUID) async {
        guard MeetingTracksWriter.repairHeader(at: wavURL),
              let size = try? fileManager.attributesOfItem(atPath: wavURL.path)[.size] as? Int,
              size > MeetingTracksWriter.headerSize
        else { return }
        let compressed = await audioCompressor(wavURL)
        let destination = recordingsDir.appendingPathComponent(
            "\(id.uuidString).tracks.\(compressed.pathExtension)"
        )
        do {
            // Only this build's folder: the other build's tracks for the same id are never touched.
            if let existing = ["flac", "wav"]
                .map({ recordingsDir.appendingPathComponent("\(id.uuidString).tracks.\($0)") })
                .first(where: { fileManager.fileExists(atPath: $0.path) }) {
                try fileManager.removeItem(at: existing)
            }
            try fileManager.moveItem(at: compressed, to: destination)
        } catch {
            Log.app.error("Failed to keep meeting tracks: \(error.localizedDescription)")
        }
        if compressed != wavURL {
            try? fileManager.removeItem(at: wavURL)
        }
    }

    // MARK: - Stats

    // MARK: - Persistence

    private func loadAndPrune() {
        // Each format finishes only its own committed delete and cleans only its own list (LIB-5).
        let hasCommittedDeletion = finishCommittedDeletion(journalV1)
        let hasCommittedV2Deletion = finishCommittedDeletion(journalV2)
        let database = database
        let recoveryURL = journalV1.recovery
        let recoveryV2URL = journalV2.recovery
        let removeRecovery = deletionRecoveryRemover
        let recDir = recordingsDir
        let result: (recordings: [Recording], resetInterrupted: Bool, complete: Bool)? = {
            // The index: the legacy JSON is imported once, then only the SQLite file is read.
            let stored: (recordings: [Recording], skipped: Int)?
            do {
                if try LibraryDatabase.importLegacyLibrary(in: appSupportDir) {
                    Log.app.notice("Recordings library moved from JSON to SQLite")
                }
                stored = database.fileExists ? try database.load() : nil
            } catch {
                Log.app.error("Failed to load recordings library: \(String(describing: error))")
                return nil
            }
            var loaded: [Recording]
            if !hasCommittedDeletion,
               let recoveryData = try? Data(contentsOf: recoveryURL),
               let recovery = try? Self.decodeDeletionRecovery(recoveryData)
            {
                if recovery.rollbackApplied == true {
                    try? removeRecovery(recoveryURL)
                    guard let stored else { return nil }
                    loaded = stored.recordings
                } else {
                    for file in recovery.stagedFiles {
                        let original = URL(fileURLWithPath: file.originalPath)
                        let staged = URL(fileURLWithPath: file.stagedPath)
                        if FileManager.default.fileExists(atPath: staged.path),
                           !FileManager.default.fileExists(atPath: original.path)
                        {
                            try? FileManager.default.moveItem(at: staged, to: original)
                        }
                    }
                    let missing = recovery.stagedFiles.filter { !FileManager.default.fileExists(atPath: $0.originalPath) }
                    // A file still waiting in the staging folder can be restored next time: keep the recovery
                    // pending, so the cleanup never deletes it.
                    guard !missing.contains(where: { FileManager.default.fileExists(atPath: $0.stagedPath) }) else {
                        Log.app.error("Recording deletion recovery could not move media files back; will retry")
                        return nil
                    }
                    // Files lost from both places must not hide the whole library on every launch: the rows
                    // without audio are dropped by the orphan scan below, the rest come back.
                    if !missing.isEmpty {
                        Log.app.error("Recording deletion recovery has missing media files; restoring the rest")
                    }
                    if let batches = recovery.batches {
                        do {
                            try batchStorage.restoreSnapshot(batches)
                        } catch {
                            Log.app.error("Failed to restore batch deletion recovery: \(error.localizedDescription)")
                            return nil
                        }
                    }
                    loaded = recovery.recordings
                    do {
                        try database.restore(recovery.recordings)
                        guard Self.writeDeletionRecovery(
                            Self.appliedRollback(recovery),
                            to: recoveryURL
                        ) else { return nil }
                        try removeRecovery(recoveryURL)
                    } catch {
                        Log.app.error("Failed to restore recording deletion recovery: \(String(describing: error))")
                    }
                }
            } else {
                guard let stored else { return nil }
                loaded = stored.recordings
            }
            // A format 2 delete that did not commit: its rows go back into the rows read above (LIB-5).
            if !hasCommittedV2Deletion,
               let recoveryData = try? Data(contentsOf: recoveryV2URL),
               let recovery = try? Self.decodeDeletionRecovery(recoveryData)
            {
                if recovery.rollbackApplied == true {
                    try? removeRecovery(recoveryV2URL)
                } else {
                    guard let restored = restoreFormatTwoDeletion(recovery, into: loaded) else { return nil }
                    loaded = restored
                }
            }
            let resetInterrupted = Self.resetInterruptedProcessingStates(in: &loaded)
            // Rows a newer build wrote and this one cannot read make the load incomplete.
            var complete = (stored?.skipped ?? 0) == 0
            // Prune orphans with a single directory scan instead of per-file fileExists
            if let contents = try? FileManager.default.contentsOfDirectory(
                at: recDir, includingPropertiesForKeys: nil
            ) {
                let names = Set(contents.map(\.lastPathComponent))
                let decodedCount = loaded.count
                loaded.removeAll { recording in
                    // Live / needs-recovery rows may have no durable audio yet.
                    if recording.audioFileName.isEmpty {
                        return !recording.status.isInProgressCapture
                    }
                    return !names.contains(recording.audioFileName)
                }
                complete = complete && loaded.count == decodedCount
            }
            return (loaded, resetInterrupted, complete)
        }()
        if !hasCommittedDeletion && !fileManager.fileExists(atPath: journalV1.recovery.path) {
            retryPendingDeletionCleanup(journalV1)
        }
        if !hasCommittedV2Deletion && !fileManager.fileExists(atPath: journalV2.recovery.path) {
            retryPendingDeletionCleanup(journalV2)
        }
        if let result {
            recordings = result.recordings
            hasLoadedLibrary = true
            loadIsComplete = result.complete
            if result.resetInterrupted {
                saveMetadata()
            }
            pruneExpiredRecordings()
        }
    }

    /// - Parameter duringDelete: true when a delete calls it right after its commit (the test hook may stop it).
    @discardableResult
    private func finishCommittedDeletion(_ journal: DeletionJournalFiles, duringDelete: Bool = false) -> Bool {
        guard fileManager.fileExists(atPath: journal.commit.path) else { return false }
        guard let data = try? Data(contentsOf: journal.commit),
              let commit = try? Self.decodeDeletionRecovery(data)
        else {
            Log.app.error("Failed to load committed recording deletion")
            return false
        }
        let paths = commit.stagedFiles.map(\.stagedPath)
        let batchArtifactPaths = commit.deferredBatchArtifactPaths ?? []
        guard paths.allSatisfy(isOwnedStagedDeletionPath),
              batchArtifactPaths.allSatisfy(TranscriptionBatchStorage.isValidDownloadedArtifactPath)
        else {
            Log.app.error("Committed recording deletion contains invalid paths")
            return false
        }

        guard paths.isEmpty || writeDeletionCleanup(paths, journal: journal) else { return true }
        if duringDelete, stops(at: .commitCleanupWritten) { return true }
        do {
            if fileManager.fileExists(atPath: journal.recovery.path) {
                try deletionRecoveryRemover(journal.recovery)
            }
        } catch {
            Log.app.warning("Failed to remove committed recording deletion journal: \(error.localizedDescription)")
        }
        if duringDelete, stops(at: .recoveryRemoved) { return true }
        retryPendingDeletionCleanup(journal)
        if duringDelete, stops(at: .stagedRemoved) { return true }
        let removedBatchArtifacts = batchStorage.removeDownloadedArtifacts(at: batchArtifactPaths)
        if !fileManager.fileExists(atPath: journal.recovery.path),
           paths.allSatisfy({ !fileManager.fileExists(atPath: $0) }),
           removedBatchArtifacts
        {
            try? fileManager.removeItem(at: journal.commit)
            if duringDelete, stops(at: .commitRemoved) { return true }
        }
        return true
    }

    private func writeDeletionCleanup(_ paths: [String], journal: DeletionJournalFiles) -> Bool {
        guard paths.allSatisfy(isOwnedStagedDeletionPath),
              let pendingPaths = pendingDeletionCleanupPaths(journal)
        else { return false }
        let mergedPaths = Array(Set(pendingPaths + paths)).sorted()
        do {
            try JSONEncoder().encode(mergedPaths).write(to: journal.cleanup, options: .atomic)
            return true
        } catch {
            Log.app.error("Failed to persist pending recording cleanup: \(error.localizedDescription)")
            return false
        }
    }

    /// Retries a format's cleanup list when no delete of that format is pending.
    private func retryIdleCleanup(_ journal: DeletionJournalFiles) {
        guard !fileManager.fileExists(atPath: journal.commit.path),
              !fileManager.fileExists(atPath: journal.recovery.path)
        else { return }
        retryPendingDeletionCleanup(journal)
    }

    private func retryPendingDeletionCleanup(_ journal: DeletionJournalFiles) {
        guard let paths = pendingDeletionCleanupPaths(journal) else { return }

        for path in paths where fileManager.fileExists(atPath: path) {
            do {
                try fileManager.removeItem(at: URL(fileURLWithPath: path))
            } catch {
                Log.app.warning("Failed to retry pending recording cleanup: \(error.localizedDescription)")
            }
        }
        removeDeletionCleanupMarkerIfComplete(paths, journal: journal)
    }

    private func pendingDeletionCleanupPaths(_ journal: DeletionJournalFiles) -> [String]? {
        guard fileManager.fileExists(atPath: journal.cleanup.path) else { return [] }
        guard let data = try? Data(contentsOf: journal.cleanup),
              let paths = try? JSONDecoder().decode([String].self, from: data),
              paths.allSatisfy(isOwnedStagedDeletionPath)
        else {
            Log.app.error("Pending recording cleanup contains invalid paths")
            return nil
        }
        return paths
    }

    private func removeDeletionCleanupMarkerIfComplete(_ paths: [String], journal: DeletionJournalFiles) {
        guard paths.allSatisfy({ !fileManager.fileExists(atPath: $0) }) else { return }
        try? fileManager.removeItem(at: journal.cleanup)
    }

    /// Puts back a format 2 delete that did not commit (LIB-5): staged files move back (same rule as format 1),
    /// batches are restored, and the deleted rows go back into `rows` in their old place.
    /// - Returns: the rows to load; nil when the library is not loaded now (the journal stays pending).
    private func restoreFormatTwoDeletion(_ recovery: RecordingDeletionRecovery, into rows: [Recording]) -> [Recording]? {
        let fm = FileManager.default
        for file in recovery.stagedFiles {
            let original = URL(fileURLWithPath: file.originalPath)
            let staged = URL(fileURLWithPath: file.stagedPath)
            if fm.fileExists(atPath: staged.path), !fm.fileExists(atPath: original.path) {
                try? fm.moveItem(at: staged, to: original)
            }
        }
        let missing = recovery.stagedFiles.filter { !fm.fileExists(atPath: $0.originalPath) }
        // A file still staged can be restored next time: keep the journal pending, so no cleanup deletes it.
        guard !missing.contains(where: { fm.fileExists(atPath: $0.stagedPath) }) else {
            Log.app.error("Recording deletion recovery could not move media files back; will retry")
            return nil
        }
        if !missing.isEmpty {
            Log.app.error("Recording deletion recovery has missing media files; restoring the rest")
        }
        if let batches = recovery.batches {
            do {
                try batchStorage.restoreSnapshot(batches)
            } catch {
                Log.app.error("Failed to restore batch deletion recovery: \(error.localizedDescription)")
                return nil
            }
        }
        let restored = Self.rowsRestoring(recovery.deletedRecordings ?? [], into: rows, order: recovery.orderedIDs ?? [])
        do {
            try database.restore(restored)
            guard Self.writeDeletionRecovery(Self.appliedRollback(recovery), to: journalV2.recovery) else { return nil }
            try deletionRecoveryRemover(journalV2.recovery)
        } catch {
            Log.app.error("Failed to restore recording deletion recovery: \(String(describing: error))")
        }
        Log.app.notice("Recording deletion rolled back: \(recovery.deletedRecordings?.count ?? 0, privacy: .public) rows restored")
        return restored
    }

    /// `rows` plus the deleted rows they lack. Rows named in `order` take that order; rows it does not name (added
    /// after the journal, for example by an older build) stay on top in their own order (LIB-5).
    nonisolated static func rowsRestoring(_ deleted: [Recording], into rows: [Recording], order: [UUID]) -> [Recording] {
        let present = Set(rows.map(\.id))
        let all = rows + deleted.filter { !present.contains($0.id) }
        let position = Dictionary(order.enumerated().map { ($1, $0) }, uniquingKeysWith: { first, _ in first })
        let newer = all.filter { position[$0.id] == nil }
        let known = all.filter { position[$0.id] != nil }.sorted { position[$0.id]! < position[$1.id]! }
        return newer + known
    }

    private func isOwnedStagedDeletionPath(_ path: String) -> Bool {
        Self.isOwnedStagedDeletionPath(path, in: appSupportDir)
    }

    private nonisolated static func isOwnedStagedDeletionPath(
        _ path: String,
        in appDirectory: URL
    ) -> Bool {
        let url = URL(fileURLWithPath: path).standardizedFileURL
        let allowedParents = [
            appDirectory.appendingPathComponent("Recordings").standardizedFileURL,
            appDirectory.appendingPathComponent("InProgressRecordings").standardizedFileURL,
        ]
        let name = url.lastPathComponent
        return allowedParents.contains(url.deletingLastPathComponent())
            && name.hasPrefix(".")
            && name.contains(".deleting-")
    }

    nonisolated static func allowsMutations(in appDirectory: URL) -> Bool {
        // A pending delete of either format blocks changes, each by the format 1 rules (LIB-5). Format 2 files hold
        // no library rows, so reading them on every change is cheap.
        allowsMutations(journal: .formatOne(in: appDirectory), in: appDirectory)
            && allowsMutations(journal: .formatTwo(in: appDirectory), in: appDirectory)
    }

    private nonisolated static func allowsMutations(journal: DeletionJournalFiles, in appDirectory: URL) -> Bool {
        let commitURL = journal.commit
        if FileManager.default.fileExists(atPath: commitURL.path) {
            guard let data = try? Data(contentsOf: commitURL),
                  let commit = try? decodeDeletionRecovery(data)
            else { return false }
            return commit.stagedFiles.allSatisfy({
                isOwnedStagedDeletionPath($0.stagedPath, in: appDirectory)
            }) && (commit.deferredBatchArtifactPaths ?? []).allSatisfy(
                TranscriptionBatchStorage.isValidDownloadedArtifactPath
            )
        }
        let recoveryURL = journal.recovery
        guard FileManager.default.fileExists(atPath: recoveryURL.path) else { return true }
        guard let data = try? Data(contentsOf: recoveryURL),
              let recovery = try? decodeDeletionRecovery(data)
        else { return false }
        return recovery.rollbackApplied == true
    }

    private func allowsLibraryMutation() -> Bool {
        let allowed = Self.allowsMutations(in: appSupportDir)
        if !allowed {
            Log.app.warning("Recording library mutation blocked by pending deletion recovery")
        }
        return allowed
    }

    @discardableResult
    nonisolated static func resetInterruptedProcessingStates(
        in recordings: inout [Recording]
    ) -> Bool {
        var didReset = false
        for index in recordings.indices {
            switch recordings[index].status {
            case .processing:
                recordings[index].status = .unprocessed
                recordings[index].errorMessage = nil
                didReset = true
            case .recording:
                let previous = recordings[index]
                let endedAt = previous.endedAt ?? Date()
                let duration = max(0, endedAt.timeIntervalSince(previous.createdAt))
                recordings[index] = Recording(
                    id: previous.id,
                    createdAt: previous.createdAt,
                    endedAt: endedAt,
                    type: previous.type,
                    audioFileName: previous.audioFileName,
                    durationSeconds: previous.durationSeconds > 0 ? previous.durationSeconds : duration,
                    fileSizeBytes: previous.fileSizeBytes,
                    status: .needsRecovery,
                    transcriptionText: previous.transcriptionText,
                    errorMessage: nil,
                    statusDetail: nil,
                    processedAt: previous.processedAt,
                    chapters: previous.chapters,
                    sourceDevice: previous.sourceDevice,
                    translationTargetLanguageCode: previous.translationTargetLanguageCode,
                    recoverySource: previous.recoverySource ?? .orphanedSession,
                    sourceFileName: previous.sourceFileName,
                    sourceFileSizeBytes: previous.sourceFileSizeBytes,
                    remoteSource: previous.remoteSource,
                    sourceCaptionArtifacts: previous.sourceCaptionArtifacts,
                    generatedTranscriptProvenance: previous.generatedTranscriptProvenance,
                    transcriptSegments: previous.transcriptSegments,
                    title: previous.title,
                    description: previous.description,
                    transcriptHistory: previous.transcriptHistory,
                    trimRange: previous.trimRange,
            calendarMeeting: previous.calendarMeeting,
            calendarCandidates: previous.calendarCandidates,
            calendarLinkDeclined: previous.calendarLinkDeclined,
            project: previous.project,
            tags: previous.tags,
            people: previous.people,
            speakerNames: previous.speakerNames
                )
                didReset = true
            default:
                break
            }
        }
        return didReset
    }

    /// `changed`: the one row this change touched (LIB-4); the write compares and writes only that row. nil =
    /// compare every row (inserts, deletes, multi-row changes).
    private func saveMetadata(changed: UUID? = nil) {
        let snapshot = recordings
        let revision = ownRevision
        let hint = changeHint(changed)
        let database = database
        let legacyURL = legacyMetadataURL
        let pipeline = derivedPipeline
        metadataWriteQueue.async {
            _ = Self.persist(snapshot, revision: revision, hint: hint, to: database, legacyURL: legacyURL, pipeline: pipeline)
        }
    }

    /// The changed id and its position in the snapshot about to be written.
    private func changeHint(_ id: UUID?) -> (ids: Set<UUID>, index: [UUID: Int])? {
        guard let id else { return nil }
        return ([id], position(of: id).map { [id: $0] } ?? [:])
    }

    /// Waits for metadata writes already queued, on quit, so the last change reaches the disk.
    func flushPendingWrites() {
        metadataWriteQueue.sync {}
    }

    #if DEBUG
        /// Tests: the rows the last library write wrote (after `flushPendingWrites` for async saves).
        var lastSyncStatsForTests: LibraryDatabase.SyncStats {
            let database = database
            return metadataWriteQueue.sync { database.lastSyncStats }
        }

        /// Tests: rows the last library write compared (LIB-4).
        var lastRowsComparedForTests: Int {
            let database = database
            return metadataWriteQueue.sync { database.lastRowsCompared }
        }
    #endif

    private func saveMetadataSynchronously(changed: UUID? = nil) -> Bool {
        let snapshot = recordings
        let revision = ownRevision
        let hint = changeHint(changed)
        let database = database
        let legacyURL = legacyMetadataURL
        let writeFails = metadataWriteFails
        let pipeline = derivedPipeline
        return metadataWriteQueue.sync {
            guard !writeFails() else { return false }
            return Self.persist(snapshot, revision: revision, hint: hint, to: database, legacyURL: legacyURL, pipeline: pipeline)
        }
    }

    /// Writes the rows that changed since the last write. Runs on `metadataWriteQueue`.
    private nonisolated static func persist(_ snapshot: [Recording], revision: Int, hint: (ids: Set<UUID>, index: [UUID: Int])? = nil,
                                            to database: LibraryDatabase, legacyURL: URL,
                                            pipeline: LibraryDerivedPipeline?) -> Bool {
        // A JSON library that was not imported (it did not decode) must not be hidden behind a new index.
        guard database.fileExists || !FileManager.default.fileExists(atPath: legacyURL.path) else {
            Log.app.error("Recordings library not saved: the JSON library was not imported yet")
            return false
        }
        do {
            try database.sync(snapshot, changed: hint?.ids, snapshotIndex: hint?.index ?? [:])
            pipeline?.afterPersist(revision: revision)
            return true
        } catch {
            Log.app.error("Failed to save recordings library: \(String(describing: error))")
            return false
        }
    }

    private nonisolated static func writeDeletionRecovery(
        _ recovery: RecordingDeletionRecovery,
        to url: URL
    ) -> Bool {
        do {
            let encoder = JSONEncoder()
            encoder.dateEncodingStrategy = .iso8601
            try encoder.encode(recovery).write(to: url, options: .atomic)
            return true
        } catch {
            Log.app.error("Failed to save recording deletion recovery: \(error.localizedDescription)")
            return false
        }
    }

    private nonisolated static func decodeDeletionRecovery(_ data: Data) throws -> RecordingDeletionRecovery {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        return try decoder.decode(RecordingDeletionRecovery.self, from: data)
    }

    private nonisolated static func appliedRollback(
        _ recovery: RecordingDeletionRecovery
    ) -> RecordingDeletionRecovery {
        RecordingDeletionRecovery(
            recordings: recovery.recordings,
            batches: recovery.batches,
            stagedFiles: recovery.stagedFiles,
            deferredBatchArtifactPaths: recovery.deferredBatchArtifactPaths,
            rollbackApplied: true,
            format: recovery.format,
            deletedRecordings: recovery.deletedRecordings,
            orderedIDs: recovery.orderedIDs
        )
    }

    private func shouldSaveRecording(type: Recording.RecordingType) -> Bool {
        let policy = SettingsStorage.shared.historyRetentionPolicy(for: type)
        guard policy.savesNewRecordings else {
            Log.app.info("Skipping recording history save because \(type.rawValue) retention is Never")
            return false
        }
        return true
    }

    private func pruneExpiredRecordingsIfEnabled() {
        pruneExpiredRecordings()
    }

    private func replaceStoredAudioFile(
        id: UUID,
        from sourceURL: URL,
        to replacementURL: URL,
        moveOnly: Bool
    ) -> URL {
        guard allowsLibraryMutation(),
              let index = position(of: id),
              audioFileURL(for: recordings[index]) == sourceURL
        else {
            try? fileManager.removeItem(at: replacementURL)
            return sourceURL
        }
        let recording = recordings[index]
        let replacementFileName = replacementURL.lastPathComponent
        let replacementFileSize: Int64 = if let attrs = try? fileManager.attributesOfItem(atPath: replacementURL.path),
                                            let size = attrs[.size] as? Int64
        {
            size
        } else {
            recording.fileSizeBytes
        }

        do {
            if moveOnly {
                try fileManager.moveItem(at: sourceURL, to: replacementURL)
            } else {
                try fileManager.removeItem(at: sourceURL)
            }

            recordings[index] = Recording(
                id: recording.id,
                createdAt: recording.createdAt,
                endedAt: recording.endedAt,
                type: recording.type,
                audioFileName: replacementFileName,
                durationSeconds: recording.durationSeconds,
                fileSizeBytes: replacementFileSize,
                status: recording.status,
                transcriptionText: recording.transcriptionText,
                errorMessage: recording.errorMessage,
                statusDetail: recording.statusDetail,
                processedAt: recording.processedAt,
                chapters: recording.chapters,
                sourceDevice: recording.sourceDevice,
                translationTargetLanguageCode: recording.translationTargetLanguageCode,
                recoverySource: recording.recoverySource,
                sourceFileName: recording.sourceFileName,
                sourceFileSizeBytes: recording.sourceFileSizeBytes,
                remoteSource: recording.remoteSource,
                sourceCaptionArtifacts: recording.sourceCaptionArtifacts,
                generatedTranscriptProvenance: recording.generatedTranscriptProvenance,
                transcriptSegments: recording.transcriptSegments,
                title: recording.title,
                description: recording.description,
                transcriptHistory: recording.transcriptHistory,
                trimRange: recording.trimRange,
                calendarMeeting: recording.calendarMeeting,
                calendarCandidates: recording.calendarCandidates,
                calendarLinkDeclined: recording.calendarLinkDeclined,
                project: recording.project,
                tags: recording.tags,
                people: recording.people,
                speakerNames: recording.speakerNames
            )
            saveMetadata(changed: id)

            Log.app.info(
                "Recording storage optimized: \(recording.audioFileName) → \(replacementFileName), \(recording.fileSizeBytes) → \(replacementFileSize) bytes"
            )
            return replacementURL
        } catch {
            Log.app.warning("Failed to replace stored recording audio: \(error.localizedDescription)")
            if !moveOnly {
                try? fileManager.removeItem(at: replacementURL)
            }
            return sourceURL
        }
    }

    private func detectedAudioFileExtension(for audioData: Data) -> String {
        if audioData.count >= 4, String(data: audioData.prefix(4), encoding: .ascii) == "fLaC" {
            return "flac"
        }

        if audioData.count >= 12,
           String(data: audioData.prefix(4), encoding: .ascii) == "RIFF",
           String(data: audioData.dropFirst(8).prefix(4), encoding: .ascii) == "WAVE"
        {
            return "wav"
        }

        // AAC in .m4a, the format a processed recording is kept in.
        if audioData.count >= 8, String(data: audioData.dropFirst(4).prefix(4), encoding: .ascii) == "ftyp" {
            return "m4a"
        }

        return "wav"
    }

    private func detectedAudioFileExtension(for fileURL: URL) -> String {
        guard let handle = try? FileHandle(forReadingFrom: fileURL) else {
            return fileURL.pathExtension.lowercased()
        }
        defer { try? handle.close() }

        let header = (try? handle.read(upToCount: 12)) ?? Data()
        return detectedAudioFileExtension(for: header)
    }
}

/// Result of `compactStoredAudio`. `.deferred` must not be remembered as a session failure:
/// work started, so the same file is tried again when the Mac is free.
enum AudioCompactionOutcome: Equatable, Sendable {
    case done
    case deferred
    case failed
}
