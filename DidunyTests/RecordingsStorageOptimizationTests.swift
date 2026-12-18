import AVFoundation
@testable import Diduny
import SQLite3
import XCTest

extension JSONEncoder {
    static var iso8601: JSONEncoder {
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        return encoder
    }
}

/// Runs raw SQL on a library file, as another build would.
func sqlite(_ url: URL, _ sql: String) throws {
    var db: OpaquePointer?
    defer { sqlite3_close_v2(db) }
    guard sqlite3_open_v2(url.path, &db, SQLITE_OPEN_READWRITE, nil) == SQLITE_OK,
          sqlite3_exec(db, sql, nil, nil, nil) == SQLITE_OK
    else { throw CocoaError(.fileWriteUnknown) }
}

/// A 440 Hz tone as 16-bit PCM WAV.
func writeTone(to url: URL, seconds: Double, sampleRate: Double = 48000, channels: AVAudioChannelCount = 1) throws {
    let settings: [String: Any] = [
        AVFormatIDKey: kAudioFormatLinearPCM, AVSampleRateKey: sampleRate, AVNumberOfChannelsKey: channels,
        AVLinearPCMBitDepthKey: 16, AVLinearPCMIsFloatKey: false, AVLinearPCMIsBigEndianKey: false,
    ]
    let file = try AVAudioFile(forWriting: url, settings: settings)
    let frames = AVAudioFrameCount(seconds * sampleRate)
    let buffer = try XCTUnwrap(AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: frames))
    buffer.frameLength = frames
    for channel in 0 ..< Int(channels) {
        for frame in 0 ..< Int(frames) {
            buffer.floatChannelData![channel][frame] = Float(0.3 * sin(2 * .pi * 440 * Double(frame) / sampleRate))
        }
    }
    try file.write(from: buffer)
}

// MARK: - SQLite index

final class LibraryDatabaseTests: XCTestCase {
    private var directory: URL!

    override func setUpWithError() throws {
        directory = FileManager.default.temporaryDirectory.appendingPathComponent("LibraryDatabaseTests-\(UUID())")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: directory)
    }

    private func uniqueSequences(in directory: URL) -> Set<Int64> {
        var db: OpaquePointer?
        let url = directory.appendingPathComponent(LibraryDatabase.fileName)
        guard sqlite3_open_v2(url.path, &db, SQLITE_OPEN_READONLY, nil) == SQLITE_OK else { return [] }
        defer { sqlite3_close_v2(db) }
        var statement: OpaquePointer?
        guard sqlite3_prepare_v2(db, "SELECT seq FROM recordings", -1, &statement, nil) == SQLITE_OK else { return [] }
        defer { sqlite3_finalize(statement) }
        var values: Set<Int64> = []
        while sqlite3_step(statement) == SQLITE_ROW {
            values.insert(sqlite3_column_int64(statement, 0))
        }
        return values
    }

    private func recording(
        _ title: String, at seconds: TimeInterval, transcript: String? = nil,
        duration: TimeInterval = 61.5, id: UUID = UUID()
    ) -> Recording {
        Recording(
            id: id, createdAt: Date(timeIntervalSince1970: seconds), type: .meeting, audioFileName: "\(title).flac",
            durationSeconds: duration, fileSizeBytes: 1234, status: transcript == nil ? .unprocessed : .transcribed,
            transcriptionText: transcript, sourceDevice: nil,
            transcriptSegments: transcript.map { [TimedTranscriptSegment(startMilliseconds: 0, endMilliseconds: 900, speaker: "1", text: $0)] },
            title: title,
            transcriptHistory: transcript.map { [TranscriptVersion(createdAt: Date(timeIntervalSince1970: seconds + 5), kind: .cloud, text: $0)] }
        )
    }

    func test_aTitleChangeRewritesOnlyItsRow_notTheTranscripts() throws {
        let long = String(repeating: "word ", count: 20000)
        let database = LibraryDatabase(url: directory.appendingPathComponent(LibraryDatabase.fileName))
        var rows = [recording("new", at: 200, transcript: long), recording("old", at: 100, transcript: long)]
        try database.sync(rows)
        XCTAssertEqual(database.lastSyncStats, .init(rowWrites: 2, transcriptWrites: 2, deletes: 0))

        rows[1].title = "Renamed"
        try database.sync(rows)
        XCTAssertEqual(database.lastSyncStats, .init(rowWrites: 1, transcriptWrites: 0, deletes: 0))

        rows[0].transcriptionText = "edited"
        try database.sync(rows)
        XCTAssertEqual(database.lastSyncStats, .init(rowWrites: 0, transcriptWrites: 1, deletes: 0))

        try database.sync([rows[0]])
        XCTAssertEqual(database.lastSyncStats, .init(rowWrites: 0, transcriptWrites: 0, deletes: 1))

        try database.sync([rows[0]])
        XCTAssertEqual(database.lastSyncStats, .init())
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory), [rows[0]])
    }

    func test_newRowsLoadNewestFirst_inTheOrderTheLibraryKeepsThem() throws {
        let database = LibraryDatabase(url: directory.appendingPathComponent(LibraryDatabase.fileName))
        let a = recording("a", at: 300), b = recording("b", at: 100)
        try database.sync([a, b])
        // An import with an older date is still inserted at the top of the library.
        let c = recording("c", at: 50)
        try database.sync([c, a, b])
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory)?.map(\.title), ["c", "a", "b"])
    }

    func test_restoringADeletedRowKeepsItsPlace() throws {
        let database = LibraryDatabase(url: directory.appendingPathComponent(LibraryDatabase.fileName))
        let a = recording("a", at: 300), b = recording("b", at: 200), c = recording("c", at: 100)
        try database.sync([a, b, c])
        try database.sync([a, b])
        try database.sync([a, b, c])
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory)?.map(\.title), ["a", "b", "c"])
    }

    func test_aCrashRecoveryRestoreKeepsTheDeletedRowsPlace() throws {
        let url = directory.appendingPathComponent(LibraryDatabase.fileName)
        let a = recording("a", at: 300), b = recording("b", at: 200), c = recording("c", at: 100)
        let first = LibraryDatabase(url: url)
        try first.sync([a, b, c])
        try first.sync([a, c])
        first.close()
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory)?.map(\.title), ["a", "c"])
        // The next launch: a new connection loads the survivors, then restores the recovery snapshot.
        let relaunched = LibraryDatabase(url: url)
        _ = try relaunched.load()
        try relaunched.restore([a, b, c])
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory)?.map(\.title), ["a", "b", "c"])
        // A new recording still goes on top.
        let d = recording("d", at: 50)
        try relaunched.sync([d, a, b, c])
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory)?.map(\.title), ["d", "a", "b", "c"])
    }

    func test_aRestoreKeepsNewRowsAboveARowThisBuildCannotRead() throws {
        let url = directory.appendingPathComponent(LibraryDatabase.fileName)
        let a = recording("a", at: 300), b = recording("b", at: 200)
        try LibraryDatabase(url: url).sync([a, b])
        try sqlite(url, "INSERT INTO recordings (id, seq, created_at, type, status, audio_file_name, meta) VALUES ('\(UUID().uuidString)', 9, 0, 'meeting', 'unprocessed', 'x.flac', X'00')")
        let relaunched = LibraryDatabase(url: url)
        _ = try relaunched.load()
        try relaunched.restore([a, b])
        let c = recording("c", at: 50)
        try relaunched.sync([c, a, b])
        // a and b restored to 2 and 1; the unreadable row keeps 9, so c must take 10, not 3.
        XCTAssertEqual(uniqueSequences(in: directory), [1, 2, 9, 10])
    }

    func test_aFailedWriteDoesNotKeepASequenceForTheUnwrittenRow() throws {
        let database = LibraryDatabase(url: directory.appendingPathComponent(LibraryDatabase.fileName))
        let a = recording("a", at: 1)
        try database.sync([a])

        let bad = recording("bad", at: 2, duration: .nan)
        XCTAssertThrowsError(try database.sync([a, bad]))
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory)?.map(\.title), ["a"])

        let c = recording("c", at: 3)
        try database.sync([c, a])
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory)?.map(\.title), ["c", "a"])
        XCTAssertEqual(uniqueSequences(in: directory).count, 2)

        let restored = recording("bad", at: 2, id: bad.id)
        try database.sync([c, restored, a])
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory)?.map(\.title), ["bad", "c", "a"])
        XCTAssertEqual(uniqueSequences(in: directory).count, 3)
    }

    func test_aCompleteReadThrowsWhenARowDoesNotDecode() throws {
        let database = LibraryDatabase(url: directory.appendingPathComponent(LibraryDatabase.fileName))
        try database.sync([recording("ok", at: 1)])
        database.close()
        try sqlite(
            directory.appendingPathComponent(LibraryDatabase.fileName),
            """
            INSERT INTO recordings (id, seq, created_at, type, status, audio_file_name, meta)
            VALUES ('00000000-0000-0000-0000-000000000099', 99, 0, 'meeting', 'transcribed', 'x.wav', x'00')
            """
        )
        XCTAssertEqual(try LibraryDatabase.readLibrary(in: directory)?.skipped, 1)
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory)?.map(\.title), ["ok"])
        XCTAssertThrowsError(try LibraryDatabase.readCompleteRecordings(in: directory))
    }

    func test_legacyJSONSkippedRowsAreCounted() throws {
        let good = try JSONEncoder.iso8601.encode([recording("ok", at: 2)])
        let mixed = Data("[{\"broken\": true},".utf8) + good.dropFirst()
        try mixed.write(to: directory.appendingPathComponent(LibraryDatabase.legacyFileName))

        let snapshot = try XCTUnwrap(LibraryDatabase.readLibrary(in: directory))
        XCTAssertEqual(snapshot.skipped, 1)
        XCTAssertEqual(snapshot.recordings.map(\.title), ["ok"])
        XCTAssertThrowsError(try LibraryDatabase.readCompleteRecordings(in: directory))
    }

    func test_importMovesTheJSONOnce_andKeepsItAsABackup() throws {
        let rows = [recording("new", at: 1_765_000_000.25, transcript: "Привіт"), recording("old", at: 1_700_000_000)]
        let legacy = directory.appendingPathComponent(LibraryDatabase.legacyFileName)
        try JSONEncoder.iso8601.encode(rows).write(to: legacy)
        let decodedFromJSON = try XCTUnwrap(LibraryDatabase.readRecordings(in: directory))

        XCTAssertTrue(try LibraryDatabase.importLegacyLibrary(in: directory))

        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory), decodedFromJSON)
        XCTAssertFalse(FileManager.default.fileExists(atPath: legacy.path))
        XCTAssertTrue(FileManager.default.fileExists(
            atPath: directory.appendingPathComponent(LibraryDatabase.legacyBackupFileName).path
        ))
        XCTAssertFalse(try LibraryDatabase.importLegacyLibrary(in: directory))
    }

    func test_aJSONThatDoesNotDecodeIsNotImported_andStays() throws {
        let legacy = directory.appendingPathComponent(LibraryDatabase.legacyFileName)
        try Data("[{\"broken\": true}]".utf8).write(to: legacy)

        XCTAssertThrowsError(try LibraryDatabase.importLegacyLibrary(in: directory))

        XCTAssertTrue(FileManager.default.fileExists(atPath: legacy.path))
        let leftovers = try FileManager.default.contentsOfDirectory(atPath: directory.path)
        XCTAssertEqual(leftovers, [LibraryDatabase.legacyFileName])
    }

    func test_aReaderSeesTheLibraryWhileTheAppHoldsItOpen_andAfter() throws {
        var database: LibraryDatabase? = LibraryDatabase(url: directory.appendingPathComponent(LibraryDatabase.fileName))
        let row = recording("open", at: 10, transcript: "text")
        try database?.sync([row])
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory), [row])
        database = nil
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory), [row])
    }
}

// MARK: - Library storage on SQLite

@MainActor
final class RecordingsLibrarySQLiteTests: XCTestCase {
    private var directory: URL!

    override func setUp() async throws {
        directory = FileManager.default.temporaryDirectory.appendingPathComponent("RecordingsLibrarySQLiteTests-\(UUID())")
        try FileManager.default.createDirectory(at: directory.appendingPathComponent("Recordings"), withIntermediateDirectories: true)
    }

    override func tearDown() async throws {
        try? FileManager.default.removeItem(at: directory)
    }

    func test_launchImportsTheJSONLibrary_andLaterChangesNeverWriteJSON() throws {
        let existing = Recording(id: UUID(), createdAt: Date(timeIntervalSince1970: floor(Date().timeIntervalSince1970)), type: .meeting,
                                 audioFileName: "existing.flac", durationSeconds: 1, fileSizeBytes: 3,
                                 status: .transcribed, transcriptionText: "Hello", sourceDevice: nil)
        try Data("abc".utf8).write(to: directory.appendingPathComponent("Recordings/existing.flac"))
        try JSONEncoder.iso8601.encode([existing]).write(to: directory.appendingPathComponent(LibraryDatabase.legacyFileName))

        let store = RecordingsLibraryStorage(baseDirectory: directory, batchStorage: try TranscriptionBatchStorage(baseDirectory: directory))
        XCTAssertEqual(store.recordings, [existing])
        XCTAssertTrue(store.updateDetails(id: existing.id, title: "Renamed", description: ""))

        XCTAssertFalse(FileManager.default.fileExists(atPath: directory.appendingPathComponent(LibraryDatabase.legacyFileName).path))
        let reloaded = RecordingsLibraryStorage(baseDirectory: directory, batchStorage: try TranscriptionBatchStorage(baseDirectory: directory))
        XCTAssertEqual(reloaded.recordings.first?.title, "Renamed")
        XCTAssertEqual(reloaded.recordings.first?.transcriptionText, "Hello")
    }

    func test_aJSONLibraryThatDidNotImportIsNeverHiddenBehindANewIndex() throws {
        let legacy = directory.appendingPathComponent(LibraryDatabase.legacyFileName)
        try Data("not json".utf8).write(to: legacy)
        let store = RecordingsLibraryStorage(baseDirectory: directory, batchStorage: try TranscriptionBatchStorage(baseDirectory: directory))
        XCTAssertFalse(store.hasLoadedLibrary)

        XCTAssertNil(store.saveRecording(audioData: Data([1]), type: .voice, duration: 1, forceSave: true))

        XCTAssertEqual(try Data(contentsOf: legacy), Data("not json".utf8))
        XCTAssertFalse(FileManager.default.fileExists(atPath: directory.appendingPathComponent(LibraryDatabase.fileName).path))
    }

    func test_hasPersistedLibrary_seesTheSQLiteIndex() throws {
        let empty = directory.appendingPathComponent("empty")
        try FileManager.default.createDirectory(at: empty, withIntermediateDirectories: true)
        XCTAssertFalse(RecordingsLibraryStorage.hasPersistedLibrary(in: empty))
        try LibraryDatabase(url: empty.appendingPathComponent(LibraryDatabase.fileName)).sync([])
        XCTAssertTrue(RecordingsLibraryStorage.hasPersistedLibrary(in: empty))
    }
}

// MARK: - One small file per processed recording

@MainActor
final class RecordingCompactionTests: XCTestCase {
    private var directory: URL!
    private var storage: RecordingsLibraryStorage!
    private var recordingsDirectory: URL { directory.appendingPathComponent("Recordings") }

    override func setUp() async throws {
        directory = FileManager.default.temporaryDirectory.appendingPathComponent("RecordingCompactionTests-\(UUID())")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        storage = RecordingsLibraryStorage(baseDirectory: directory, batchStorage: try TranscriptionBatchStorage(baseDirectory: directory))
    }

    override func tearDown() async throws {
        try? FileManager.default.removeItem(at: directory)
    }

    /// A processed meeting with a WAV file and a 2-channel copy, as the app keeps them today.
    private func processedMeeting(seconds: Double = 3, text: String? = "Hello") throws -> UUID {
        let source = directory.appendingPathComponent("source.wav")
        try writeTone(to: source, seconds: seconds)
        let id = try XCTUnwrap(storage.saveRecording(audioURL: source, type: .meeting, duration: seconds,
                                                     transcriptionText: text, forceSave: true))
        try writeTone(to: recordingsDirectory.appendingPathComponent("\(id.uuidString).tracks.wav"), seconds: seconds, sampleRate: 16000, channels: 2)
        return id
    }

    private func files() throws -> Set<String> {
        Set(try FileManager.default.contentsOfDirectory(atPath: recordingsDirectory.path))
    }

    func test_aProcessedMeetingKeepsOneM4AFile_andEveryEngineCanReadIt() async throws {
        let id = try processedMeeting()
        XCTAssertEqual(storage.compactionCandidates(), [id])

        let done = await storage.compactStoredAudio(id: id)

        XCTAssertEqual(done, .done)
        let row = try XCTUnwrap(storage.recordings.first { $0.id == id })
        XCTAssertEqual(row.audioFileName, "\(id.uuidString).m4a")
        XCTAssertEqual(try files(), ["\(id.uuidString).m4a"])
        let url = storage.audioFileURL(for: row)
        XCTAssertEqual(row.fileSizeBytes, try XCTUnwrap(FileManager.default.attributesOfItem(atPath: url.path)[.size] as? Int64))
        XCTAssertEqual(storage.compactionCandidates(), [])

        // AAC-LC, 16 kHz, mono.
        let file = try AVAudioFile(forReading: url)
        XCTAssertEqual(file.fileFormat.streamDescription.pointee.mFormatID, kAudioFormatMPEG4AAC)
        XCTAssertEqual(file.fileFormat.sampleRate, 16000)
        XCTAssertEqual(file.fileFormat.channelCount, 1)

        // Whisper and Parakeet decode through AudioConverter into 16 kHz mono PCM.
        let samples = try AudioConverter.convertToWhisperFormat(audioData: Data(contentsOf: url))
        XCTAssertEqual(Double(samples.count) / 16000, 3, accuracy: 0.1)
        XCTAssertGreaterThan(samples.map { $0 * $0 }.reduce(0, +) / Float(samples.count), 0.01)

        // The cloud gets a type it accepts, and the queue does not turn the file back into FLAC.
        XCTAssertEqual(AsyncTranscriptionJobService.fileUploadMetadata(for: url).contentType, "audio/mp4")
        let prepared = await storage.optimizeStoredRecordingIfNeeded(id: id)
        XCTAssertEqual(prepared, url)
        XCTAssertEqual(try files(), ["\(id.uuidString).m4a"])

        // The index points at the new file after a relaunch.
        let reloaded = RecordingsLibraryStorage(baseDirectory: directory, batchStorage: try TranscriptionBatchStorage(baseDirectory: directory))
        XCTAssertEqual(reloaded.recordings.first?.audioFileName, "\(id.uuidString).m4a")
    }

    func test_anUnprocessedRecordingKeepsItsLosslessFiles() async throws {
        let id = try processedMeeting(text: nil)
        let before = try files()

        XCTAssertEqual(storage.compactionCandidates(), [])
        let done = await storage.compactStoredAudio(id: id)

        XCTAssertEqual(done, .failed)
        XCTAssertEqual(try files(), before)
    }

    func test_whenTheEncoderFailsTheOriginalStays() async throws {
        let id = try XCTUnwrap(storage.saveRecording(audioData: Data("RIFF....WAVEnot audio".utf8), type: .voice,
                                                     duration: 1, transcriptionText: "Hi", forceSave: true))
        let before = try XCTUnwrap(storage.recordings.first { $0.id == id })

        let done = await storage.compactStoredAudio(id: id)

        XCTAssertEqual(done, .failed)
        XCTAssertEqual(storage.recordings.first { $0.id == id }, before)
        XCTAssertEqual(try files(), [before.audioFileName])
    }

    func test_encoderStopReasonSurvivesALaterIdleCheck() async throws {
        let input = directory.appendingPathComponent("long.wav")
        try writeTone(to: input, seconds: 8)
        let output = directory.appendingPathComponent("out.m4a")
        var checks = 0
        do {
            try await AudioCompressionService.convertToLibraryAAC(
                input: input, output: output,
                shouldContinue: {
                    checks += 1
                    return checks != 2
                },
                watchdogInterval: .milliseconds(1)
            )
            XCTFail("the watchdog must stop the encoder")
        } catch AudioCompressionService.CompressionError.stoppedBecauseWorkStarted {
            XCTAssertGreaterThanOrEqual(checks, 1)
        } catch {
            XCTFail("watchdog stop must not look like an encoder failure: \(error)")
        }
        let id = try processedMeeting(seconds: 8)
        var compactChecks = 0
        let outcome = await storage.compactStoredAudio(id: id, watchdogInterval: .milliseconds(1)) {
            compactChecks += 1
            return compactChecks != 2
        }
        XCTAssertEqual(outcome, .deferred)
    }

    func test_whenWorkStartsTheOriginalStays() async throws {
        let id = try processedMeeting()
        let before = try XCTUnwrap(storage.recordings.first { $0.id == id })

        let done = await storage.compactStoredAudio(id: id, shouldContinue: { false })

        XCTAssertEqual(done, .deferred)
        XCTAssertEqual(storage.recordings.first { $0.id == id }?.audioFileName, before.audioFileName)
        XCTAssertTrue(try files().contains(before.audioFileName))
        XCTAssertFalse(try files().contains { $0.contains("compacting") })
    }

    func test_anOldFileLeftByACrashIsRemoved() async throws {
        let id = try processedMeeting()
        let first = await storage.compactStoredAudio(id: id)
        XCTAssertEqual(first, .done)
        try Data("left".utf8).write(to: recordingsDirectory.appendingPathComponent("\(id.uuidString).flac"))
        XCTAssertEqual(storage.compactionCandidates(), [id])

        let second = await storage.compactStoredAudio(id: id)

        XCTAssertEqual(second, .done)
        XCTAssertEqual(try files(), ["\(id.uuidString).m4a"])
    }

    func test_compactorWaitsWhileTheMacIsBusy_thenCompacts() async throws {
        let id = try processedMeeting()
        var busy = true
        let compactor = RecordingStorageCompactor(storage: storage, isIdle: { !busy }, pause: .milliseconds(20), gap: .zero)

        let pass = Task { await compactor.runPass() }
        try await Task.sleep(for: .milliseconds(200))
        XCTAssertNotEqual(storage.recordings.first { $0.id == id }?.audioFileName, "\(id.uuidString).m4a")

        busy = false
        await pass.value
        XCTAssertEqual(storage.recordings.first { $0.id == id }?.audioFileName, "\(id.uuidString).m4a")
    }

    func test_compactorUsesTheSystemSchedulerNotATimer() async throws {
        let periodic = FakeBackgroundScheduler()
        let compactor = RecordingStorageCompactor(storage: storage, isIdle: { false }, periodic: periodic)
        compactor.start()
        XCTAssertEqual(periodic.startCount, 1)
        XCTAssertEqual(periodic.interval, 15 * 60)
        XCTAssertEqual(compactor.scheduleCount, 1, "the look 60 s after launch")
        periodic.fire()
        XCTAssertEqual(periodic.doneCount, 1)
        for _ in 0 ..< 50 where compactor.scheduleCount < 2 {
            try await Task.sleep(for: .milliseconds(10))
        }
        XCTAssertEqual(compactor.scheduleCount, 2)
    }

    func test_compactorDoesNotWorkWhenTheMacIsHot() {
        for (state, mayWork) in [(ProcessInfo.ThermalState.nominal, true), (.fair, true), (.serious, false), (.critical, false)] {
            let compactor = RecordingStorageCompactor(storage: storage, isIdle: { true }, thermalState: { state })
            XCTAssertEqual(compactor.mayWork, mayWork, "\(state.rawValue)")
        }
        XCTAssertFalse(RecordingStorageCompactor(storage: storage, isIdle: { false }).mayWork)
    }

    func test_compactorDoesNotGiveUpWhenWorkStopsTheEncoder() {
        XCTAssertFalse(RecordingStorageCompactor.givesUp(after: .deferred, stillCandidate: true))
        XCTAssertTrue(RecordingStorageCompactor.givesUp(after: .failed, stillCandidate: true))
        XCTAssertTrue(RecordingStorageCompactor.givesUp(after: .done, stillCandidate: true))
        XCTAssertFalse(RecordingStorageCompactor.givesUp(after: .done, stillCandidate: false))
    }
}

// MARK: - InProgressRecordings cleanup

@MainActor
final class StaleInProgressCleanupTests: XCTestCase {
    private var directory: URL!

    override func setUp() async throws {
        directory = FileManager.default.temporaryDirectory.appendingPathComponent("StaleInProgressCleanupTests-\(UUID())")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
    }

    override func tearDown() async throws {
        try? FileManager.default.removeItem(at: directory)
    }

    private func age(_ folder: URL, days: Double) throws {
        let date = Date().addingTimeInterval(-days * 86400)
        for url in try FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil) + [folder] {
            try FileManager.default.setAttributes([.modificationDate: date], ofItemAtPath: url.path)
        }
    }

    func test_staleFoldersAreClearedWithoutLosingAudio_activeAndRecentOnesStay() async throws {
        let storage = RecordingsLibraryStorage(baseDirectory: directory, batchStorage: try TranscriptionBatchStorage(baseDirectory: directory))
        let store = try InProgressRecordingStore(baseDirectory: directory.appendingPathComponent("InProgressRecordings"))
        let recovery = MeetingRecoveryService(storage: storage, inProgressStore: store)

        let staleEmpty = UUID(), recentEmpty = UUID(), active = UUID(), staleWithAudio = UUID()
        for id in [staleEmpty, recentEmpty, active] { _ = try await store.directoryURL(for: id) }
        let chunk = try await store.chunkURL(for: staleWithAudio)
        try writeTone(to: chunk, seconds: 2)
        XCTAssertNotNil(storage.beginMeetingRecording(id: staleWithAudio, type: .meeting))
        XCTAssertTrue(storage.markNeedsRecovery(id: staleWithAudio))
        for id in [staleEmpty, active, staleWithAudio] { try await age(store.directoryURL(for: id), days: 8) }
        try await age(store.directoryURL(for: recentEmpty), days: 6)

        let cleared = await AppDelegate().clearStaleInProgressMeetings(store: store, storage: storage, recovery: recovery, activeID: active)

        XCTAssertEqual(cleared, [staleEmpty, staleWithAudio])
        let remaining = try await store.allInProgressRecordingIDs()
        XCTAssertEqual(Set(remaining), [recentEmpty, active])
        let saved = try XCTUnwrap(storage.recordings.first { $0.id == staleWithAudio })
        XCTAssertEqual(saved.status, .unprocessed)
        XCTAssertEqual(saved.recoverySource, .orphanedSession)
        XCTAssertTrue(storage.hasPlayableAudio(for: saved))
    }

    func test_aStaleFolderWithOnlyTracksIsNotDeleted() async throws {
        let store = try InProgressRecordingStore(baseDirectory: directory.appendingPathComponent("InProgressRecordings"))
        let storage = RecordingsLibraryStorage(baseDirectory: directory, batchStorage: try TranscriptionBatchStorage(baseDirectory: directory))
        let recovery = MeetingRecoveryService(storage: storage, inProgressStore: store)
        let id = UUID()
        let folder = try await store.directoryURL(for: id)
        try writeTone(to: folder.appendingPathComponent("tracks.wav"), seconds: 2, sampleRate: 16000, channels: 2)
        try await age(folder, days: 8)

        let cleared = await AppDelegate().clearStaleInProgressMeetings(store: store, storage: storage, recovery: recovery, activeID: nil)

        XCTAssertEqual(cleared, [])
        XCTAssertTrue(FileManager.default.fileExists(atPath: folder.appendingPathComponent("tracks.wav").path))
    }

    func test_aStaleFolderThatCannotBeListedIsLeftInPlace() async throws {
        let store = try InProgressRecordingStore(baseDirectory: directory.appendingPathComponent("InProgressRecordings"))
        let storage = RecordingsLibraryStorage(baseDirectory: directory, batchStorage: try TranscriptionBatchStorage(baseDirectory: directory))
        let recovery = MeetingRecoveryService(storage: storage, inProgressStore: store)
        let id = UUID()
        let folder = try await store.directoryURL(for: id)
        try writeTone(to: try await store.chunkURL(for: id), seconds: 1)
        try await age(folder, days: 8)
        try FileManager.default.setAttributes([.posixPermissions: 0o000], ofItemAtPath: folder.path)
        defer { try? FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: folder.path) }

        let cleared = await AppDelegate().clearStaleInProgressMeetings(store: store, storage: storage, recovery: recovery, activeID: nil)

        XCTAssertEqual(cleared, [])
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: folder.path)
        let chunk = try await store.chunkURL(for: id)
        XCTAssertTrue(FileManager.default.fileExists(atPath: chunk.path))
    }

    func test_tracksCountAsRecordedAudio_listingFailuresDoNot() {
        let tracks = URL(fileURLWithPath: "/tmp/tracks.wav")
        let chunk = URL(fileURLWithPath: "/tmp/chunk_001.wav")
        XCTAssertTrue(StaleInProgressAudio.containsRecordedAudio(in: [tracks]))
        XCTAssertFalse(StaleInProgressAudio.containsRecordedAudio(in: [URL(fileURLWithPath: "/tmp/manifest.json")]))
        XCTAssertFalse(StaleInProgressAudio.containsRecordedAudio(in: [chunk], chunkHasNoAudio: { _ in true }))
        XCTAssertTrue(StaleInProgressAudio.containsRecordedAudio(in: [chunk], chunkHasNoAudio: { _ in false }))
    }
}
