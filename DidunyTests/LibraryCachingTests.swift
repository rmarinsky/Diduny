@testable import Diduny
import XCTest

/// LIB-0 fix tests (docs/specs/perf/04-library-notes-pages.md, LIB-0 §5): the library getters are
/// built once per change, and a row's word count once per text.
@MainActor
final class LibraryCachingTests: XCTestCase {
    private var root: URL!
    private var savedRetention: [String: Any?] = [:]
    private let retentionKeys = ["dictationTranslationHistoryRetentionPolicy", "meetingHistoryRetentionPolicy"]

    override func setUp() async throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent("LibraryCachingFix-\(UUID().uuidString)")
        for key in retentionKeys { savedRetention[key] = UserDefaults.standard.object(forKey: key) }
        SettingsStorage.shared.dictationTranslationHistoryRetentionPolicy = .forever
        SettingsStorage.shared.meetingHistoryRetentionPolicy = .forever
    }

    override func tearDown() async throws {
        for key in retentionKeys {
            if let value = savedRetention[key] ?? nil { UserDefaults.standard.set(value, forKey: key) } else {
                UserDefaults.standard.removeObject(forKey: key)
            }
        }
        try? FileManager.default.removeItem(at: root)
    }

    private func makeStorage(rows: Int, otherRows: Int = 0) async throws -> RecordingsLibraryStorage {
        let ownDir = root.appendingPathComponent("own")
        try LibraryFixture.write(into: ownDir, recordings: rows, seed: 11)
        var otherDir: URL?
        if otherRows > 0 {
            let dir = root.appendingPathComponent("other")
            try LibraryFixture.write(into: dir, recordings: otherRows, seed: 12)
            otherDir = dir
        }
        let storage = RecordingsLibraryStorage(baseDirectory: ownDir,
                                               batchStorage: try TranscriptionBatchStorage(baseDirectory: ownDir),
                                               audioCompressor: { $0 }, otherBuildDirectory: otherDir)
        for _ in 0 ..< 500 where storage.otherBuildRecordings.count != otherRows {
            try await Task.sleep(nanoseconds: 10_000_000)
        }
        XCTAssertEqual(storage.otherBuildRecordings.count, otherRows)
        return storage
    }

    func test_usageStatRows_readHundredTimes_buildsOnce() async throws {
        let storage = try await makeStorage(rows: 120)
        let start = storage.derived.builds.stats
        for _ in 0 ..< 100 { _ = storage.usageStatRows }
        XCTAssertEqual(storage.derived.builds.stats - start, 120, "one word count per row")
        XCTAssertEqual(storage.usageStatRows,
                       ReferenceLibrary.usageStatRows(own: storage.recordings, archived: storage.archivedUsageStats))

        let first = storage.recordings[0].id
        XCTAssertTrue(storage.updateDetails(id: first, title: "Renamed", description: ""))
        let afterRename = storage.derived.builds.stats
        _ = storage.usageStatRows
        XCTAssertEqual(storage.derived.builds.stats, afterRename, "a rename keeps every text: no word count again")

        storage.completeTranscription(id: storage.recordings[1].id, status: .transcribed, text: "new text of five words",
                                      segments: nil, kind: .cloud)
        _ = storage.usageStatRows
        XCTAssertEqual(storage.derived.builds.stats, afterRename + 1, "only the new text is counted")
        XCTAssertEqual(storage.usageStatRows,
                       ReferenceLibrary.usageStatRows(own: storage.recordings, archived: storage.archivedUsageStats))
    }

    func test_libraryRecordings_cachedUntilRevisionChanges() async throws {
        let storage = try await makeStorage(rows: 60, otherRows: 20)
        let a = storage.libraryRecordings
        let b = storage.libraryRecordings
        let sameBuffer = a.withUnsafeBufferPointer { pa in b.withUnsafeBufferPointer { pb in pa.baseAddress == pb.baseAddress } }
        XCTAssertTrue(sameBuffer, "the second read reuses the built list")

        storage.updateStatusDetail(id: storage.recordings[0].id, detail: "Queued")
        let c = storage.libraryRecordings
        let rebuilt = a.withUnsafeBufferPointer { pa in c.withUnsafeBufferPointer { pc in pa.baseAddress != pc.baseAddress } }
        XCTAssertTrue(rebuilt)
        XCTAssertEqual(c, ReferenceLibrary.libraryRecordings(own: storage.recordings, other: storage.otherBuildRecordings))
    }

    func test_libraryRevision_bumpsOnInPlaceRowMutationAndOtherBuildReload() async throws {
        let storage = try await makeStorage(rows: 10, otherRows: 3)
        let start = storage.libraryRevision
        storage.updateStatusDetail(id: storage.recordings[0].id, detail: "x")
        XCTAssertGreaterThan(storage.libraryRevision, start)

        let afterRow = storage.libraryRevision
        let dir = root.appendingPathComponent("other")
        let database = LibraryDatabase(url: dir.appendingPathComponent(LibraryDatabase.fileName))
        let rows = try database.load().recordings
        try database.sync(Array(rows.dropFirst()))
        database.close()
        storage.reloadOtherBuildLibrary()
        for _ in 0 ..< 500 where storage.otherBuildRecordings.count != 2 {
            try await Task.sleep(nanoseconds: 10_000_000)
        }
        XCTAssertEqual(storage.otherBuildRecordings.count, 2)
        XCTAssertGreaterThan(storage.libraryRevision, afterRow)
    }

    func test_recordingByID_andOtherBuildCheck_useTheIndex() async throws {
        let storage = try await makeStorage(rows: 30, otherRows: 5)
        for row in storage.recordings { XCTAssertEqual(storage.recording(id: row.id), row) }
        XCTAssertNil(storage.recording(id: UUID()))
        for row in storage.otherBuildRecordings { XCTAssertTrue(storage.isOtherBuildRecording(row.id)) }

        // The index follows a delete and a save.
        let gone = storage.recordings[3]
        XCTAssertTrue(storage.deleteRecordings([gone.id]))
        XCTAssertNil(storage.recording(id: gone.id))
        let newID = try XCTUnwrap(storage.saveRecording(audioData: Data([1, 2]), type: .voice, duration: 2,
                                                        transcriptionText: "hello", forceSave: true))
        XCTAssertEqual(storage.recording(id: newID)?.transcriptionText, "hello")
        XCTAssertTrue(storage.updateDetails(id: newID, title: "Indexed", description: ""))
        XCTAssertEqual(storage.recording(id: newID)?.title, "Indexed")
    }

    func test_derivedCache_reusesUntilTextChanges() {
        let cache = RecordingDerivedCache()
        var row = Recording(id: UUID(), createdAt: Date(), type: .voice, audioFileName: "a.m4a", durationSeconds: 1,
                            fileSizeBytes: 0, status: .transcribed, transcriptionText: "one two three",
                            sourceDevice: nil)
        XCTAssertEqual(cache.textStats(for: row), UsageStatRow.textStats("one two three"))
        _ = cache.textStats(for: row)
        XCTAssertEqual(cache.builds.stats, 1)
        row.transcriptionText = "one two"
        XCTAssertEqual(cache.textStats(for: row).wordCount, 2)
        XCTAssertEqual(cache.builds.stats, 2)
        XCTAssertEqual(cache.searchKey(for: row), row.searchableText)
        _ = cache.searchKey(for: row)
        XCTAssertEqual(cache.builds.keys, 1)
        cache.releaseSearchKeys()
        _ = cache.searchKey(for: row)
        XCTAssertEqual(cache.builds.keys, 2)
        cache.prune(keeping: [])
        XCTAssertEqual(cache.statsCount, 0)
    }

    /// README §2.7: timing only, not a gate.
    func test_perf_hundredReadsOn3000Rows() async throws {
        let storage = try await makeStorage(rows: 3000)
        let clock = ContinuousClock()
        let elapsed = clock.measure {
            for _ in 0 ..< 100 {
                _ = storage.libraryRecordings
                _ = storage.usageStatRows
            }
        }
        print("PERF LIB-0 100 reads of libraryRecordings+usageStatRows on 3000 rows: \(elapsed)")
    }
}
