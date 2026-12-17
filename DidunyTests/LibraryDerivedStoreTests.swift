@testable import Diduny
import SQLite3
import XCTest

/// Counts what the store recomputes; can be told to fail.
final class SpyDerivedStore: LibraryDerivedStoring {
    let inner: LibraryDerivedStoring?
    var failPrepare = false
    var failCatchUp = false
    private(set) var recomputed = 0

    init(_ inner: LibraryDerivedStoring?) { self.inner = inner }

    func prepareSchema() throws {
        if failPrepare { throw CocoaError(.fileWriteNoPermission) }
        try inner?.prepareSchema()
    }

    func loadStats() throws -> [UUID: UsageStatRow.TextStats] { try inner?.loadStats() ?? [:] }
    var maintainsSearchIndex: Bool { inner?.maintainsSearchIndex ?? false }

    func catchUp(rows: [UUID: Recording], limit: Int) throws -> (done: Int, remaining: Int) {
        if failCatchUp { throw CocoaError(.fileWriteNoPermission) }
        let result = try inner?.catchUp(rows: rows, limit: limit) ?? (done: 0, remaining: 0)
        recomputed += result.done
        return result
    }
}

/// Names of every table, index and trigger in a library file.
func librarySchemaNames(_ url: URL) -> [String] {
    var db: OpaquePointer?
    guard sqlite3_open_v2(url.path, &db, SQLITE_OPEN_READONLY, nil) == SQLITE_OK else { return [] }
    defer { sqlite3_close_v2(db) }
    var statement: OpaquePointer?
    guard sqlite3_prepare_v2(db, "SELECT type || ':' || name FROM sqlite_master ORDER BY 1", -1, &statement, nil) == SQLITE_OK
    else { return [] }
    defer { sqlite3_finalize(statement) }
    var names: [String] = []
    while sqlite3_step(statement) == SQLITE_ROW {
        names.append(String(cString: sqlite3_column_text(statement, 0)))
    }
    return names
}

/// One integer from a library file.
func libraryScalar(_ url: URL, _ sql: String) -> Int? {
    var db: OpaquePointer?
    guard sqlite3_open_v2(url.path, &db, SQLITE_OPEN_READONLY, nil) == SQLITE_OK else { return nil }
    defer { sqlite3_close_v2(db) }
    var statement: OpaquePointer?
    guard sqlite3_prepare_v2(db, sql, -1, &statement, nil) == SQLITE_OK else { return nil }
    defer { sqlite3_finalize(statement) }
    guard sqlite3_step(statement) == SQLITE_ROW else { return nil }
    return Int(sqlite3_column_int64(statement, 0))
}

/// LIB-3: stored word counts in side tables of `library.sqlite`, behind `perfStoredWordCounts` (off by default).
@MainActor
final class LibraryDerivedStoreTests: XCTestCase {
    private var root: URL!
    private var saved: [String: Any?] = [:]
    private let keys = ["dictationTranslationHistoryRetentionPolicy", "meetingHistoryRetentionPolicy",
                        SettingsStorage.PerfFlagKey.storedWordCounts]

    override func setUp() async throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent("LibraryDerived-\(UUID().uuidString)")
        for key in keys { saved[key] = UserDefaults.standard.object(forKey: key) }
        SettingsStorage.shared.dictationTranslationHistoryRetentionPolicy = .forever
        SettingsStorage.shared.meetingHistoryRetentionPolicy = .forever
    }

    override func tearDown() async throws {
        for key in keys {
            if let value = saved[key] ?? nil { UserDefaults.standard.set(value, forKey: key) } else {
                UserDefaults.standard.removeObject(forKey: key)
            }
        }
        try? FileManager.default.removeItem(at: root)
    }

    private var databaseURL: URL { root.appendingPathComponent(LibraryDatabase.fileName) }

    private func storage(_ store: ((URL) -> LibraryDerivedStoring?)? = { LibraryDerivedStore(url: $0) }) -> RecordingsLibraryStorage {
        RecordingsLibraryStorage(baseDirectory: root, batchStorage: try? TranscriptionBatchStorage(baseDirectory: root),
                                 audioCompressor: { $0 }, derivedStore: store)
    }

    private func reference(_ storage: RecordingsLibraryStorage) -> [UsageStatRow] {
        storage.recordings.map(UsageStatRow.init(recording:)) + storage.archivedUsageStats
    }

    // MARK: Flag off

    func test_flagOff_createsNoTableNoTrigger() throws {
        SettingsStorage.shared.perfStoredWordCounts = false
        try LibraryFixture.write(into: root, recordings: 40, seed: 3)
        let before = librarySchemaNames(databaseURL)
        let store = storage(nil) // the default: read from the settings
        XCTAssertTrue(store.updateDetails(id: store.recordings[0].id, title: "Renamed", description: ""))
        store.updateRecording(id: store.recordings[1].id, status: .transcribed, text: "new words here")
        store.flushPendingWrites()
        store.drainDerivedForTests()
        XCTAssertEqual(librarySchemaNames(databaseURL), before)
        XCTAssertFalse(before.contains { $0.contains("derived") || $0.contains("recording_stats") })
        XCTAssertEqual(store.usageStatRows, reference(store))
    }

    func test_flagOn_readsSettings() {
        SettingsStorage.shared.perfStoredWordCounts = false
        XCTAssertNil(LibraryDerivedStore.fromSettings(url: databaseURL))
        SettingsStorage.shared.perfStoredWordCounts = true
        XCTAssertNotNil(LibraryDerivedStore.fromSettings(url: databaseURL))
    }

    // MARK: Flag on

    func test_backfillOnce_thenStatsLoadWithoutSplitting() throws {
        try LibraryFixture.write(into: root, recordings: 3000, seed: 11)
        let first = storage()
        first.drainDerivedForTests()
        XCTAssertEqual(libraryScalar(databaseURL, "SELECT count(*) FROM derived_dirty"), 0)
        XCTAssertEqual(libraryScalar(databaseURL, "SELECT count(*) FROM recording_stats"), first.recordings.count)
        XCTAssertEqual(first.usageStatRows, reference(first))

        let spy = SpyDerivedStore(LibraryDerivedStore(url: databaseURL))
        let second = storage { _ in spy }
        second.drainDerivedForTests()
        try waitUntil { second.storedStatsDelivered }
        XCTAssertEqual(spy.recomputed, 0, "the backfill ran once")
        let rows = second.usageStatRows
        XCTAssertEqual(second.derived.builds.stats, 0, "no transcript was split")
        XCTAssertEqual(rows, reference(second))
    }

    func test_transcriptChangedByAnotherWriter_isRecounted() throws {
        try LibraryFixture.write(into: root, recordings: 60, seed: 12)
        storage().drainDerivedForTests()

        // An older build of this identity changes a transcript with plain SQL writes.
        let older = LibraryDatabase(url: databaseURL)
        var rows = try older.load().recordings
        let index = try XCTUnwrap(rows.firstIndex { $0.transcriptionText != nil })
        rows[index].transcriptionText = "one two three four five six seven"
        try older.sync(rows)
        older.close()
        XCTAssertEqual(libraryScalar(databaseURL, "SELECT count(*) FROM derived_dirty"), 1)

        let spy = SpyDerivedStore(LibraryDerivedStore(url: databaseURL))
        let next = storage { _ in spy }
        next.drainDerivedForTests()
        try waitUntil { next.storedStatsDelivered }
        XCTAssertEqual(spy.recomputed, 1)
        let stats = next.usageStatRows
        XCTAssertEqual(next.derived.builds.stats, 0)
        XCTAssertEqual(stats, reference(next))
        XCTAssertEqual(stats.first { $0.id == rows[index].id }?.wordCount, 7)
    }

    func test_titleEdit_marksNothingDirty() throws {
        try LibraryFixture.write(into: root, recordings: 30, seed: 13)
        let spy = SpyDerivedStore(LibraryDerivedStore(url: databaseURL))
        let store = storage { _ in spy }
        store.drainDerivedForTests()
        let backfilled = spy.recomputed
        XCTAssertTrue(store.updateDetails(id: store.recordings[2].id, title: "A new title", description: "x"))
        store.drainDerivedForTests()
        XCTAssertEqual(spy.recomputed, backfilled)
        XCTAssertEqual(libraryScalar(databaseURL, "SELECT count(*) FROM derived_dirty"), 0)

        store.updateRecording(id: store.recordings[3].id, status: .transcribed, text: "changed text")
        store.flushPendingWrites()
        store.drainDerivedForTests()
        XCTAssertEqual(spy.recomputed, backfilled + 1, "a transcript write marks its row")
        XCTAssertEqual(libraryScalar(databaseURL, "SELECT count(*) FROM derived_dirty"), 0)
    }

    func test_deletedRow_dropsItsStoredStats() throws {
        try LibraryFixture.write(into: root, recordings: 20, seed: 14)
        let store = storage()
        store.drainDerivedForTests()
        let victim = store.recordings[4]
        XCTAssertTrue(store.deleteRecording(victim))
        store.drainDerivedForTests()
        XCTAssertEqual(libraryScalar(databaseURL, "SELECT count(*) FROM recording_stats"), store.recordings.count)
        XCTAssertEqual(libraryScalar(databaseURL, "SELECT count(*) FROM recording_stats WHERE id = '\(victim.id.uuidString)'"), 0)
        XCTAssertEqual(store.usageStatRows.sorted { $0.id.uuidString < $1.id.uuidString },
                       reference(store).sorted { $0.id.uuidString < $1.id.uuidString })
    }

    func test_derivedFailureNeverFailsLibraryWrite() throws {
        try LibraryFixture.write(into: root, recordings: 10, seed: 15)
        for failPrepare in [true, false] {
            let spy = SpyDerivedStore(LibraryDerivedStore(url: databaseURL))
            spy.failPrepare = failPrepare
            spy.failCatchUp = true
            let store = storage { _ in spy }
            store.drainDerivedForTests()
            let id = store.recordings[1].id
            XCTAssertTrue(store.updateDetails(id: id, title: "Kept \(failPrepare)", description: ""))
            store.updateRecording(id: id, status: .transcribed, text: "words \(failPrepare)")
            store.flushPendingWrites()
            store.drainDerivedForTests()
            let onDisk = try XCTUnwrap(LibraryDatabase.readRecordings(in: root)?.first { $0.id == id })
            XCTAssertEqual(onDisk.title, "Kept \(failPrepare)")
            XCTAssertEqual(onDisk.transcriptionText, "words \(failPrepare)")
            XCTAssertEqual(store.usageStatRows, reference(store))
        }
    }

    /// The other build and the CLI read a file with side tables exactly as before.
    func test_readerWithoutSideTablesKnowledge() throws {
        try LibraryFixture.write(into: root, recordings: 25, seed: 16)
        let before = try XCTUnwrap(LibraryDatabase.readLibrary(in: root))
        let store = storage()
        store.drainDerivedForTests()
        XCTAssertTrue(librarySchemaNames(databaseURL).contains("table:recording_stats"))
        let after = try XCTUnwrap(LibraryDatabase.readLibrary(in: root))
        XCTAssertEqual(after.recordings, before.recordings)
        XCTAssertEqual(after.skipped, 0)
        XCTAssertEqual(try LibraryDatabase.readCompleteRecordings(in: root), before.recordings)
    }

    /// The triggers keep an older writer working; its inserts and deletes are marked for the next catch-up.
    func test_olderWriterInsertsAndDeletes_withTriggers() throws {
        try LibraryFixture.write(into: root, recordings: 12, seed: 17)
        storage().drainDerivedForTests()
        let older = LibraryDatabase(url: databaseURL)
        var rows = try older.load().recordings
        let removed = rows.removeLast()
        var added = rows[0]
        added = Recording(id: UUID(), createdAt: added.createdAt.addingTimeInterval(1), type: .voice,
                          audioFileName: added.audioFileName, durationSeconds: 1, fileSizeBytes: 1, status: .transcribed,
                          transcriptionText: "fresh row", sourceDevice: nil)
        rows.insert(added, at: 0)
        try older.sync(rows)
        older.close()
        XCTAssertEqual(libraryScalar(databaseURL, "SELECT count(*) FROM derived_dirty"), 2)
        XCTAssertEqual(try LibraryDatabase.readCompleteRecordings(in: root), rows)

        storage().drainDerivedForTests()
        XCTAssertEqual(libraryScalar(databaseURL, "SELECT count(*) FROM derived_dirty"), 0)
        XCTAssertEqual(libraryScalar(databaseURL, "SELECT count(*) FROM recording_stats WHERE id = '\(removed.id.uuidString)'"), 0)
        XCTAssertEqual(libraryScalar(databaseURL, "SELECT word_count FROM recording_stats WHERE id = '\(added.id.uuidString)'"), 2)
    }

    private func waitUntil(_ condition: () -> Bool, file: StaticString = #filePath, line: UInt = #line) throws {
        let deadline = Date().addingTimeInterval(5)
        while !condition(), Date() < deadline {
            RunLoop.main.run(until: Date().addingTimeInterval(0.01))
        }
        XCTAssertTrue(condition(), "timed out", file: file, line: line)
    }
}
