@testable import Diduny
import XCTest

/// LIB-1b: the trigram index narrows a search; results stay exactly `matchesSearch`. Behind `perfSearchIndex`.
@MainActor
final class LibrarySearchIndexTests: XCTestCase {
    private var root: URL!
    private var saved: [String: Any?] = [:]
    private let keys = ["dictationTranslationHistoryRetentionPolicy", "meetingHistoryRetentionPolicy",
                        SettingsStorage.PerfFlagKey.searchIndex, SettingsStorage.PerfFlagKey.storedWordCounts]

    override func setUp() async throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent("LibrarySearchIndex-\(UUID().uuidString)")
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

    private var ownDir: URL { root.appendingPathComponent("own") }
    private var databaseURL: URL { ownDir.appendingPathComponent(LibraryDatabase.fileName) }

    private func storage(parts: LibraryDerivedStore.Parts? = [.search], otherDir: URL? = nil) -> RecordingsLibraryStorage {
        RecordingsLibraryStorage(
            baseDirectory: ownDir, batchStorage: try? TranscriptionBatchStorage(baseDirectory: ownDir), audioCompressor: { $0 },
            otherBuildDirectory: otherDir,
            derivedStore: parts.map { parts in { LibraryDerivedStore(url: $0, parts: parts) } }
        )
    }

    private func waitForIndex(_ store: RecordingsLibraryStorage, file: StaticString = #filePath, line: UInt = #line) {
        store.flushPendingWrites()
        store.drainDerivedForTests()
        let deadline = Date().addingTimeInterval(5)
        while !store.searchIndexReadyForTests, Date() < deadline {
            RunLoop.main.run(until: Date().addingTimeInterval(0.01))
        }
        XCTAssertTrue(store.searchIndexReadyForTests, "index caught up", file: file, line: line)
    }

    private func waitForOtherRows(_ store: RecordingsLibraryStorage, _ count: Int) {
        let deadline = Date().addingTimeInterval(5)
        while store.otherBuildRecordings.count != count, Date() < deadline {
            RunLoop.main.run(until: Date().addingTimeInterval(0.01))
        }
        XCTAssertEqual(store.otherBuildRecordings.count, count)
    }

    func test_indexQuery_rules() {
        XCTAssertNil(RecordingsLibraryStorage.indexQuery("ab"), "fewer than 3 scalars")
        XCTAssertEqual(RecordingsLibraryStorage.indexQuery("abc"), "\"abc\"")
        XCTAssertEqual(RecordingsLibraryStorage.indexQuery("say \"hi\""), "\"say \"\"hi\"\"\"")
        XCTAssertEqual(RecordingsLibraryStorage.indexQuery("cafe\u{301}"), "\"caf\u{E9}\"", "NFC")
        XCTAssertNil(RecordingsLibraryStorage.indexQuery("x\u{20DD}yz"), "enclosing mark")
        XCTAssertNil(RecordingsLibraryStorage.indexQuery("a\u{0}bc"), "control character")
        XCTAssertNil(RecordingsLibraryStorage.indexQuery("👩‍👩‍👧 test"), "a Character of several scalars")
        XCTAssertNotNil(RecordingsLibraryStorage.indexQuery("пʼять"))
    }

    func test_flagOff_createsNothing_andScans() throws {
        UserDefaults.standard.removeObject(forKey: SettingsStorage.PerfFlagKey.searchIndex)
        UserDefaults.standard.removeObject(forKey: SettingsStorage.PerfFlagKey.storedWordCounts)
        try LibraryFixture.write(into: ownDir, recordings: 30, seed: 41)
        let before = librarySchemaNames(databaseURL)
        let store = storage(parts: nil)
        XCTAssertTrue(store.updateDetails(id: store.recordings[0].id, title: "Renamed row", description: ""))
        store.flushPendingWrites()
        store.drainDerivedForTests()
        XCTAssertEqual(librarySchemaNames(databaseURL), before)
        XCTAssertEqual(store.search("renamed row"), [store.recordings[0].id])
        XCTAssertEqual(store.searchRoutes.index, 0)
        SettingsStorage.shared.perfSearchIndex = true
        XCTAssertEqual(LibraryDerivedStore.fromSettings(url: databaseURL)?.parts, [.search])
        SettingsStorage.shared.perfStoredWordCounts = true
        XCTAssertEqual(LibraryDerivedStore.fromSettings(url: databaseURL)?.parts, [.stats, .search])
    }

    func test_fts_equalsMatchesSearch_onFixture() throws {
        try LibraryFixture.write(into: ownDir, recordings: 250, seed: 31)
        let otherDir = root.appendingPathComponent("other")
        try LibraryFixture.write(into: otherDir, recordings: 50, seed: 32)
        let store = storage(otherDir: otherDir)
        waitForOtherRows(store, 50)
        waitForIndex(store)
        XCTAssertTrue(librarySchemaNames(databaseURL).contains("table:search_doc"))
        XCTAssertEqual(libraryScalar(databaseURL, "SELECT count(*) FROM search_doc"), store.recordings.count)

        let rows = store.libraryRecordings
        let allIDs = Set(rows.map(\.id))
        let texts = rows.map(\.searchableText)
        let queries = LibrarySearchQueries.generated(from: rows, count: 300) + LibrarySearchQueries.adversarial
            + ["café", "cafe\u{301}", "пʼять", "п'ять", "ґанок", "straße", "ΣΟΦΟΣ".lowercased(), "istanbul", "x\ty", "e\u{301}"]
        for query in queries {
            let expected = Set(rows.indices.filter { Recording.searchableText(texts[$0], matches: query) }.map { rows[$0].id })
            XCTAssertEqual(store.search(query) ?? allIDs, expected, query.debugDescription)
        }
        let answered = store.searchRoutes.index
        print("LIB-1b: \(answered) of \(queries.count) queries through the index")
        XCTAssertGreaterThan(answered * 2, queries.count, "the index answers at least half of the queries")
    }

    /// Not a gate: the time per query through the index next to the LIB-1a scan, same fixture and queries.
    func test_indexSearchTimePerQuery_report() throws {
        try LibraryFixture.write(into: ownDir, recordings: 250, seed: 31)
        let otherDir = root.appendingPathComponent("other")
        try LibraryFixture.write(into: otherDir, recordings: 50, seed: 32)
        let indexed = storage(otherDir: otherDir)
        waitForOtherRows(indexed, 50)
        waitForIndex(indexed)
        let scanned = storage(parts: nil, otherDir: otherDir)
        waitForOtherRows(scanned, 50)
        let queries = LibrarySearchQueries.generated(from: indexed.libraryRecordings, count: 100)
        _ = indexed.search("warm")
        _ = scanned.search("warm")
        let clock = ContinuousClock()
        let viaIndex = clock.measure { for query in queries { _ = indexed.search(query) } }
        let viaScan = clock.measure { for query in queries { _ = scanned.search(query) } }
        print("LIB-1b search: \(indexed.libraryRecordings.count) rows, index \(viaIndex / queries.count) per query, " +
              "scan \(viaScan / queries.count) per query (\(indexed.searchRoutes.index) through the index)")
    }

    func test_editThenSearchImmediately_findsRow() throws {
        try LibraryFixture.write(into: ownDir, recordings: 40, seed: 33)
        let store = storage()
        waitForIndex(store)
        let id = store.recordings[5].id
        XCTAssertTrue(store.updateDetails(id: id, title: "zzqx unique", description: ""))
        let routes = store.searchRoutes
        XCTAssertEqual(store.search("zzqx unique"), [id])
        XCTAssertEqual(store.searchRoutes.scan, routes.scan + 1, "before the catch-up: the scan")
        waitForIndex(store)
        XCTAssertEqual(store.search("zzqx unique"), [id])
        XCTAssertEqual(store.searchRoutes.index, routes.index + 1, "after the catch-up: the index")

        // A delete leaves the index too.
        XCTAssertTrue(store.deleteRecording(try XCTUnwrap(store.recording(id: id))))
        waitForIndex(store)
        XCTAssertEqual(store.search("zzqx unique"), [])
        XCTAssertEqual(libraryScalar(databaseURL, "SELECT count(*) FROM search_doc WHERE id = '\(id.uuidString)'"), 0)
    }

    func test_olderWriterChange_isIndexedAfterRelaunch() throws {
        try LibraryFixture.write(into: ownDir, recordings: 30, seed: 34)
        waitForIndex(storage())
        let older = LibraryDatabase(url: databaseURL)
        var rows = try older.load().recordings
        rows[3].title = "qqvx from an older build"
        try older.sync(rows)
        older.close()
        XCTAssertEqual(libraryScalar(databaseURL, "SELECT count(*) FROM derived_dirty"), 1, "the UPDATE trigger marked it")

        let store = storage()
        waitForIndex(store)
        let routes = store.searchRoutes
        XCTAssertEqual(store.search("qqvx from"), [rows[3].id])
        XCTAssertEqual(store.searchRoutes.index, routes.index + 1)
    }

    func test_readersUnaffected_andTurningSearchOffDropsItsTables() throws {
        try LibraryFixture.write(into: ownDir, recordings: 25, seed: 35)
        let before = try XCTUnwrap(LibraryDatabase.readLibrary(in: ownDir))
        waitForIndex(storage())
        let after = try XCTUnwrap(LibraryDatabase.readLibrary(in: ownDir))
        XCTAssertEqual(after.recordings, before.recordings)
        XCTAssertEqual(after.skipped, 0)
        XCTAssertEqual(try LibraryDatabase.readCompleteRecordings(in: ownDir), before.recordings)

        // Stats only: the search part is dropped, so it can never be stale when turned on again.
        let statsOnly = storage(parts: [.stats])
        statsOnly.drainDerivedForTests()
        let names = librarySchemaNames(databaseURL)
        XCTAssertFalse(names.contains("table:search_doc"))
        XCTAssertFalse(names.contains("trigger:derived_dirty_rec_upd"))
        XCTAssertTrue(names.contains("table:recording_stats"))
        XCTAssertTrue(statsOnly.updateDetails(id: statsOnly.recordings[0].id, title: "wwzz again", description: ""))

        let again = storage()
        waitForIndex(again)
        XCTAssertEqual(again.search("wwzz again"), [again.recordings[0].id])
        XCTAssertFalse(librarySchemaNames(databaseURL).contains("table:recording_stats"))
    }
}
