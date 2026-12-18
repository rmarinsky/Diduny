@testable import Diduny
import SQLite3
import XCTest

/// LIB-4 safety net (C1): after each single-row mutator the file holds exactly what memory holds, with the rows
/// written today; a failed write is retried by the next write. Passes before LIB-4.
@MainActor
final class LibrarySyncCharacterizationTests: XCTestCase {
    private var root: URL!
    private var saved: [String: Any?] = [:]
    private let keys = ["dictationTranslationHistoryRetentionPolicy", "meetingHistoryRetentionPolicy"]
    private var failNextWrite = false

    override func setUp() async throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent("LibrarySync-\(UUID().uuidString)")
        for key in keys { saved[key] = UserDefaults.standard.object(forKey: key) }
        SettingsStorage.shared.dictationTranslationHistoryRetentionPolicy = .forever
        SettingsStorage.shared.meetingHistoryRetentionPolicy = .forever
        try LibraryFixture.write(into: root, recordings: 300, seed: 21)
    }

    override func tearDown() async throws {
        for key in keys {
            if let value = saved[key] ?? nil { UserDefaults.standard.set(value, forKey: key) } else {
                UserDefaults.standard.removeObject(forKey: key)
            }
        }
        try? FileManager.default.removeItem(at: root)
    }

    private func storage() -> RecordingsLibraryStorage {
        RecordingsLibraryStorage(
            baseDirectory: root, batchStorage: try? TranscriptionBatchStorage(baseDirectory: root),
            metadataWriteFails: { [unowned self] in
                defer { failNextWrite = false }
                return failNextWrite
            },
            audioCompressor: { $0 }
        )
    }

    /// A new storage on the same folder reads what memory held.
    private func assertReloadEqualsMemory(_ store: RecordingsLibraryStorage, _ label: String,
                                          file: StaticString = #filePath, line: UInt = #line) {
        store.flushPendingWrites()
        let reloaded = storage()
        XCTAssertEqual(reloaded.recordings.count, store.recordings.count, label, file: file, line: line)
        // The file keeps dates in whole seconds (ISO 8601), so memory is compared as the file stores it.
        XCTAssertTrue(reloaded.recordings == store.recordings.map(Self.asStored), label, file: file, line: line)
    }

    static func asStored(_ recording: Recording) -> Recording {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        return (try? decoder.decode(Recording.self, from: JSONEncoder.iso8601.encode(recording))) ?? recording
    }

    private func assertStats(_ store: RecordingsLibraryStorage, rows: Int, transcripts: Int, _ label: String,
                             file: StaticString = #filePath, line: UInt = #line) {
        store.flushPendingWrites()
        XCTAssertEqual(store.lastSyncStatsForTests, .init(rowWrites: rows, transcriptWrites: transcripts, deletes: 0), label,
                       file: file, line: line)
    }

    private func meeting(_ store: RecordingsLibraryStorage, skip: Int = 0) throws -> Recording {
        try XCTUnwrap(store.recordings.filter { $0.type.isMeetingLike && $0.calendarMeeting == nil && $0.status == .transcribed }
            .dropFirst(skip).first)
    }

    private func calendarEvent(_ title: String) -> CalendarMeeting {
        CalendarMeeting(id: "event-\(title)", calendarID: "work", title: title,
                        start: Date(timeIntervalSince1970: 1_790_000_000), end: Date(timeIntervalSince1970: 1_790_003_600))
    }

    func test_singleRowMutators_fileEqualsMemory_andWriteOneRow() async throws {
        let store = storage()
        let voice = try XCTUnwrap(store.recordings.first { $0.type == .voice && $0.status == .transcribed })

        store.updateStatusDetail(id: voice.id, detail: "Waiting")
        assertStats(store, rows: 1, transcripts: 0, "updateStatusDetail")

        XCTAssertTrue(store.updateDetails(id: voice.id, title: "Renamed", description: "About"))
        assertStats(store, rows: 1, transcripts: 0, "updateDetails")

        XCTAssertTrue(store.updateOrganization(id: voice.id) { $0.tags = ["alpha", "beta"]; $0.project = "P" })
        assertStats(store, rows: 1, transcripts: 0, "updateOrganization")

        XCTAssertTrue(store.updateTrimRange(id: voice.id, range: AudioTrimRange(startSeconds: 1, endSeconds: voice.durationSeconds - 1)))
        assertStats(store, rows: 1, transcripts: 1, "updateTrimRange")

        store.updateRecording(id: voice.id, status: .transcribed, text: "edited text")
        assertStats(store, rows: 1, transcripts: 1, "updateRecording")

        let youtube = RemoteMediaSourceMetadata(provider: "youtube", mediaID: "m1", canonicalURL: URL(string: "https://example.com/v")!,
                                                title: "Video", channelName: "Channel")
        store.updateRemoteArtifacts(id: voice.id, remoteSource: youtube)
        assertStats(store, rows: 1, transcripts: 0, "updateRemoteArtifacts")

        store.completeTranscription(id: voice.id, status: .transcribed, text: "complete text", segments: nil, kind: .cloud)
        assertStats(store, rows: 1, transcripts: 1, "completeTranscription")
        assertReloadEqualsMemory(store, "voice row")

        let first = try meeting(store)
        XCTAssertTrue(store.linkCalendarMeeting(id: first.id, meeting: calendarEvent("A")))
        assertStats(store, rows: 1, transcripts: 0, "linkCalendarMeeting")

        let second = try meeting(store)
        XCTAssertTrue(store.setCalendarCandidates(id: second.id, candidates: [calendarEvent("B"), calendarEvent("C")]))
        assertStats(store, rows: 1, transcripts: 0, "setCalendarCandidates")

        XCTAssertTrue(store.chooseCalendarMeeting(id: second.id, meeting: calendarEvent("C")))
        assertStats(store, rows: 1, transcripts: 0, "chooseCalendarMeeting")

        XCTAssertTrue(store.setCalendarLink(id: second.id, .init(meeting: nil, candidates: nil, declined: true)))
        assertStats(store, rows: 1, transcripts: 0, "setCalendarLink")

        XCTAssertTrue(store.markNeedsRecovery(id: first.id, endedAt: Date(timeIntervalSince1970: 1_790_000_100), durationSeconds: 42))
        assertStats(store, rows: 1, transcripts: 0, "markNeedsRecovery")
        assertReloadEqualsMemory(store, "meeting rows")
    }

    /// `replaceStoredAudioFile` (through `optimizeStoredRecordingIfNeeded`) and `compactStoredAudio`.
    func test_audioFileMutators_fileEqualsMemory_andWriteOneRow() async throws {
        let store = storage()
        // A FLAC stream in a `.wav` file: the optimizer only renames it (replaceStoredAudioFile, moveOnly).
        let flacNamedWav = root.appendingPathComponent("source.wav")
        try (Data("fLaC".utf8) + Data(count: 64)).write(to: flacNamedWav)
        let renamed = try XCTUnwrap(store.saveRecording(audioURL: flacNamedWav, type: .voice, duration: 2, transcriptionText: "x y"))
        store.flushPendingWrites()
        let optimized = await store.optimizeStoredRecordingIfNeeded(id: renamed)
        XCTAssertEqual(optimized?.pathExtension, "flac")
        assertStats(store, rows: 1, transcripts: 0, "replaceStoredAudioFile")

        let tone = root.appendingPathComponent("tone.wav")
        try writeTone(to: tone, seconds: 1)
        let compacted = try XCTUnwrap(store.saveRecording(audioURL: tone, type: .voice, duration: 1, transcriptionText: "tone"))
        store.flushPendingWrites()
        let outcome = await store.compactStoredAudio(id: compacted, watchdogInterval: .milliseconds(100))
        XCTAssertEqual(outcome, .done)
        assertStats(store, rows: 1, transcripts: 0, "compactStoredAudio")
        assertReloadEqualsMemory(store, "audio rows")
    }

    func test_failedWriteIsRetriedByNextWrite() throws {
        let store = storage()
        let a = store.recordings[3], b = store.recordings[7]
        failNextWrite = true
        XCTAssertFalse(store.updateDetails(id: a.id, title: "A changed", description: ""))
        XCTAssertEqual(store.recording(id: a.id), a, "memory restored")
        XCTAssertTrue(store.updateDetails(id: b.id, title: "B changed", description: ""))
        let reloaded = storage()
        XCTAssertEqual(reloaded.recording(id: a.id), a)
        XCTAssertEqual(reloaded.recording(id: b.id)?.title, "B changed")
    }

    /// An async save that fails (the file is locked by another writer) is written by the next save.
    func test_failedAsyncWriteIsRetriedByNextWrite() throws {
        let store = storage()
        let a = store.recordings[4], b = store.recordings[9]
        var lock: OpaquePointer?
        XCTAssertEqual(sqlite3_open_v2(root.appendingPathComponent(LibraryDatabase.fileName).path, &lock, SQLITE_OPEN_READWRITE, nil), SQLITE_OK)
        XCTAssertEqual(sqlite3_exec(lock, "BEGIN IMMEDIATE", nil, nil, nil), SQLITE_OK)
        store.updateStatusDetail(id: a.id, detail: "Detail of A")
        store.flushPendingWrites() // fails after the busy timeout
        sqlite3_exec(lock, "ROLLBACK", nil, nil, nil)
        sqlite3_close_v2(lock)
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: root)?.first { $0.id == a.id }?.statusDetail, a.statusDetail)

        XCTAssertTrue(store.updateDetails(id: b.id, title: "B changed", description: ""))
        let reloaded = storage()
        XCTAssertEqual(reloaded.recording(id: a.id)?.statusDetail, "Detail of A")
        XCTAssertEqual(reloaded.recording(id: b.id)?.title, "B changed")
        XCTAssertTrue(reloaded.recordings == store.recordings.map(Self.asStored))
    }
}
