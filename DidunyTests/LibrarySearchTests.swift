@testable import Diduny
import XCTest

/// LIB-1a: the storage search returns exactly the rows `matchesSearch` returns, over cached keys.
@MainActor
final class LibrarySearchTests: XCTestCase {
    private var root: URL!
    private var savedRetention: [String: Any?] = [:]
    private let retentionKeys = ["dictationTranslationHistoryRetentionPolicy", "meetingHistoryRetentionPolicy"]

    override func setUp() async throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent("LibrarySearch-\(UUID().uuidString)")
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
        try LibraryFixture.write(into: ownDir, recordings: rows, seed: 31)
        var otherDir: URL?
        if otherRows > 0 {
            let dir = root.appendingPathComponent("other")
            try LibraryFixture.write(into: dir, recordings: otherRows, seed: 32)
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

    func test_search_equalsMatchesSearch_onFixture() async throws {
        let storage = try await makeStorage(rows: 250, otherRows: 50)
        let rows = storage.libraryRecordings
        let allIDs = Set(rows.map(\.id))
        // `matchesSearch` is `searchableText(_:matches:)` over the row's `searchableText`; building that text once
        // per row keeps the run short. Every 25th query also goes through `matchesSearch` itself.
        let texts = rows.map(\.searchableText)
        for (index, query) in (LibrarySearchQueries.generated(from: rows, count: 300) + LibrarySearchQueries.adversarial).enumerated() {
            let expected = Set(rows.indices.filter { Recording.searchableText(texts[$0], matches: query) }.map { rows[$0].id })
            XCTAssertEqual(storage.search(query) ?? allIDs, expected, query)
            if index % 25 == 0 { XCTAssertEqual(Set(rows.filter { $0.matchesSearch(query) }.map(\.id)), expected, query) }
        }
    }

    func test_blankQuery_isNil() async throws {
        let storage = try await makeStorage(rows: 5)
        for query in ["", "  ", "\n", " \t\n "] { XCTAssertNil(storage.search(query)) }
    }

    func test_oneRowChange_rebuildsOneKey() async throws {
        let storage = try await makeStorage(rows: 120)
        _ = storage.search("the")
        let built = storage.derived.builds.keys
        XCTAssertEqual(built, 120)
        _ = storage.search("and")
        XCTAssertEqual(storage.derived.builds.keys, built, "keys are reused")
        storage.updateStatusDetail(id: storage.recordings[7].id, detail: "Waiting")
        _ = storage.search("the")
        XCTAssertEqual(storage.derived.builds.keys, built + 1)
        storage.releaseSearchKeys()
        _ = storage.search("the")
        XCTAssertEqual(storage.derived.builds.keys, built + 1 + 120, "a closed page rebuilds on the next search")
    }

    func test_otherBuildRowsSearchable() async throws {
        let storage = try await makeStorage(rows: 10, otherRows: 10)
        let other = try XCTUnwrap(storage.otherBuildRecordings.first { ($0.transcriptionText?.count ?? 0) > 20 })
        let query = String(try XCTUnwrap(other.transcriptionText).prefix(12))
        XCTAssertTrue(try XCTUnwrap(storage.search(query)).contains(other.id))
    }

    /// The view's filter gives what its old computed property gave.
    func test_filtered_equalsTheOldExpression() async throws {
        let storage = try await makeStorage(rows: 200)
        let rows = storage.libraryRecordings
        let calendars: [Set<String>] = [[], ["work"]]
        for query in ["", "a", "зу", "the "] {
            for segment in RecordingsSegment.allCases {
                for listFilter in [nil] + RecordingsLibraryView.RecordingTypeFilter.allCases.map(Optional.some) {
                    for calendarIDs in calendars {
                        let old = rows.filter { recording in
                            segment.matches(recording) && (listFilter?.matches(recording) ?? true)
                                && recording.matchesCalendars(calendarIDs)
                                && Recording.searchableText(recording.searchableText, matches: query)
                        }
                        let new = RecordingsLibraryView.filtered(rows, hits: storage.search(query), segment: segment,
                                                                 listFilter: listFilter, calendars: calendarIDs)
                        XCTAssertEqual(new.map(\.id), old.map(\.id))
                    }
                }
            }
        }
    }

    /// Not a gate: prints the time one storage search takes over the fixture (LIB-1b decides on it).
    func test_searchTimePerQuery_report() async throws {
        let storage = try await makeStorage(rows: 250, otherRows: 50)
        let queries = LibrarySearchQueries.generated(from: storage.libraryRecordings, count: 100)
        _ = storage.search("warm")
        let clock = ContinuousClock()
        let elapsed = clock.measure { for query in queries { _ = storage.search(query) } }
        print("LIB-1a search: \(storage.libraryRecordings.count) rows, \(elapsed / queries.count) per query")
    }
}
