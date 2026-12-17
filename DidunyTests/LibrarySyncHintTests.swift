@testable import Diduny
import SQLite3
import XCTest

/// LIB-4: a single-row change compares and writes only that row; a failed hinted write is retried; anything the
/// hint cannot cover falls back to the full diff; the DEBUG verifier reports a wrong hint.
final class LibrarySyncHintTests: XCTestCase {
    private var directory: URL!

    override func setUpWithError() throws {
        directory = FileManager.default.temporaryDirectory.appendingPathComponent("LibrarySyncHint-\(UUID())")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: directory)
    }

    private var url: URL { directory.appendingPathComponent(LibraryDatabase.fileName) }

    private func rows(_ count: Int) -> [Recording] {
        (0 ..< count).map { index in
            Recording(id: UUID(), createdAt: Date(timeIntervalSince1970: TimeInterval(2_000_000 - index)), type: .voice,
                      audioFileName: "\(index).m4a", durationSeconds: 3, fileSizeBytes: 10, status: .transcribed,
                      transcriptionText: "text \(index)", sourceDevice: nil, title: "row \(index)")
        }
    }

    /// Holds the write lock from another connection, so the next write fails after the busy timeout.
    private func withWriterLock(_ body: () throws -> Void) rethrows {
        var lock: OpaquePointer?
        sqlite3_open_v2(url.path, &lock, SQLITE_OPEN_READWRITE, nil)
        sqlite3_exec(lock, "BEGIN IMMEDIATE", nil, nil, nil)
        defer {
            sqlite3_exec(lock, "ROLLBACK", nil, nil, nil)
            sqlite3_close_v2(lock)
        }
        try body()
    }

    func test_hintedWrite_comparesOneRow() throws {
        let database = LibraryDatabase(url: url)
        var snapshot = rows(500)
        try database.sync(snapshot)
        XCTAssertEqual(database.lastRowsCompared, 500)
        snapshot[42].title = "Renamed"
        try database.sync(snapshot, changed: [snapshot[42].id], snapshotIndex: [snapshot[42].id: 42])
        XCTAssertEqual(database.lastRowsCompared, 1)
        XCTAssertEqual(database.lastSyncStats, .init(rowWrites: 1, transcriptWrites: 0, deletes: 0))
        // A wrong position is looked up.
        snapshot[7].transcriptionText = "changed"
        try database.sync(snapshot, changed: [snapshot[7].id], snapshotIndex: [snapshot[7].id: 99])
        XCTAssertEqual(database.lastSyncStats, .init(rowWrites: 0, transcriptWrites: 1, deletes: 0))
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory), snapshot)
    }

    func test_hintedFailure_isRetriedByNextHintedWrite_andByAFullWrite() throws {
        let database = LibraryDatabase(url: url)
        var snapshot = rows(20)
        try database.sync(snapshot)
        snapshot[3].title = "A"
        try withWriterLock {
            XCTAssertThrowsError(try database.sync(snapshot, changed: [snapshot[3].id]))
        }
        snapshot[5].title = "B"
        try database.sync(snapshot, changed: [snapshot[5].id])
        XCTAssertEqual(database.lastSyncStats.rowWrites, 2, "the failed row is written with the next hint")
        XCTAssertEqual(database.lastRowsCompared, 2)
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory), snapshot)

        snapshot[8].title = "C"
        try withWriterLock {
            XCTAssertThrowsError(try database.sync(snapshot, changed: [snapshot[8].id]))
        }
        try database.sync(snapshot)
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory), snapshot, "a full write retries it too")
        snapshot[9].title = "D"
        try database.sync(snapshot, changed: [snapshot[9].id])
        XCTAssertEqual(database.lastRowsCompared, 1, "the retry set was cleared by the full write")
    }

    func test_failedFullWrite_makesTheNextHintAFullDiff() throws {
        let database = LibraryDatabase(url: url)
        var snapshot = rows(20)
        try database.sync(snapshot)
        snapshot[2].title = "unhinted"
        try withWriterLock {
            XCTAssertThrowsError(try database.sync(snapshot))
        }
        snapshot[4].title = "hinted"
        try database.sync(snapshot, changed: [snapshot[4].id])
        XCTAssertEqual(database.lastRowsCompared, 20)
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory), snapshot)
    }

    func test_hintWithInsertOrDelete_fallsBackToFullDiff() throws {
        let database = LibraryDatabase(url: url)
        var snapshot = rows(30)
        try database.sync(snapshot)
        let extra = rows(1)[0]
        snapshot.insert(Recording(id: UUID(), createdAt: Date(timeIntervalSince1970: 3_000_000), type: .voice,
                                  audioFileName: "new.m4a", durationSeconds: 1, fileSizeBytes: 1, status: .unprocessed,
                                  sourceDevice: nil), at: 0)
        _ = extra
        try database.sync(snapshot, changed: [snapshot[5].id])
        XCTAssertEqual(database.lastRowsCompared, 31)
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory), snapshot)

        snapshot.remove(at: 10)
        try database.sync(snapshot, changed: [snapshot[5].id])
        XCTAssertEqual(database.lastRowsCompared, 30)
        XCTAssertEqual(database.lastSyncStats.deletes, 1)
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: directory), snapshot)

        // More ids than the limit: full diff.
        let many = Set(snapshot.prefix(LibraryDatabase.maxHintedRows + 1).map(\.id))
        try database.sync(snapshot, changed: many)
        XCTAssertEqual(database.lastRowsCompared, 30)
    }

    func test_debugVerifier_catchesAWrongHint() throws {
        let saved = LibraryDatabase.hintedSyncMismatch
        defer { LibraryDatabase.hintedSyncMismatch = saved }
        var reported: Set<UUID> = []
        LibraryDatabase.hintedSyncMismatch = { reported = $0 }
        let database = LibraryDatabase(url: url)
        var snapshot = rows(10)
        try database.sync(snapshot)
        snapshot[1].title = "A"
        snapshot[6].title = "B, not hinted"
        try database.sync(snapshot, changed: [snapshot[1].id])
        XCTAssertEqual(reported, [snapshot[6].id])
        XCTAssertEqual(database.unsyncedIDs(snapshot), [snapshot[6].id])
    }
}

/// LIB-4 through the storage: a rename on a large library compares one row.
@MainActor
final class LibraryStorageSyncHintTests: XCTestCase {
    private var root: URL!
    private var saved: [String: Any?] = [:]
    private let keys = ["dictationTranslationHistoryRetentionPolicy", "meetingHistoryRetentionPolicy"]

    override func setUp() async throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent("LibraryStorageSyncHint-\(UUID().uuidString)")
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

    func test_titleEdit_compares1Row_on5000() throws {
        try LibraryFixture.write(into: root, recordings: 5000, seed: 5)
        let store = RecordingsLibraryStorage(baseDirectory: root, batchStorage: try TranscriptionBatchStorage(baseDirectory: root),
                                             audioCompressor: { $0 })
        XCTAssertEqual(store.recordings.count, 5000)
        let id = store.recordings[1234].id
        let elapsed = ContinuousClock().measure {
            XCTAssertTrue(store.updateDetails(id: id, title: "Renamed", description: ""))
        }
        XCTAssertEqual(store.lastRowsComparedForTests, 1)
        XCTAssertEqual(store.lastSyncStatsForTests, .init(rowWrites: 1, transcriptWrites: 0, deletes: 0))
        XCTAssertTrue(store.updateOrganization(id: id) { $0.tags = ["x"] })
        XCTAssertEqual(store.lastRowsComparedForTests, 1)
        print("PERF LIB-4 rename on 5000 rows: \(elapsed)")
        XCTAssertEqual(try LibraryDatabase.readRecordings(in: root)?.first { $0.id == id }?.title, "Renamed")
    }
}
