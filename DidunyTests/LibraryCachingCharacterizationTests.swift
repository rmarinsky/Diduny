@testable import Diduny
import Observation
import XCTest

/// LIB-0 safety net (docs/specs/perf/04-library-notes-pages.md, LIB-0 §3). Written before the library
/// getters were cached and passing on that code: the cached getters must return what
/// `ReferenceLibrary` (today's code) returns, and every view that reads them must still update.
@MainActor
final class LibraryCachingCharacterizationTests: XCTestCase {
    private var root: URL!
    private var savedRetention: [String: Any?] = [:]
    private let retentionKeys = ["dictationTranslationHistoryRetentionPolicy", "meetingHistoryRetentionPolicy"]

    override func setUp() async throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent("LibraryCaching-\(UUID().uuidString)")
        for key in retentionKeys { savedRetention[key] = UserDefaults.standard.object(forKey: key) }
        // Fixture dates go back two years: a retention left by another test would prune them at load.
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

    // MARK: Fixture

    private struct Library {
        let storage: RecordingsLibraryStorage
        let ownDir: URL
        let otherDir: URL?
    }

    /// Own library of `own` rows; with `other` > 0 a second library that also holds the `overlap`
    /// newest own rows (the same id in both builds shows the own row).
    private func makeLibrary(own: Int, other: Int = 0, overlap: Int = 0) async throws -> Library {
        let ownDir = root.appendingPathComponent("own")
        try LibraryFixture.write(into: ownDir, recordings: own, seed: 42)
        var otherDir: URL?
        var expectedOther = 0
        if other > 0 {
            let dir = root.appendingPathComponent("other")
            try LibraryFixture.write(into: dir, recordings: other, seed: 7)
            if overlap > 0 {
                let ownRows = try XCTUnwrap(LibraryDatabase.readRecordings(in: ownDir))
                var shared = Array(ownRows.prefix(overlap))
                for index in shared.indices { shared[index].title = "Other build copy \(index)" }
                // `load` first: `sync` diffs against the rows this connection has read.
                let database = LibraryDatabase(url: dir.appendingPathComponent(LibraryDatabase.fileName))
                let otherRows = try database.load().recordings
                try database.sync((otherRows + shared).sorted { $0.createdAt > $1.createdAt })
                database.close()
            }
            expectedOther = other + overlap
            otherDir = dir
        }
        let storage = RecordingsLibraryStorage(
            baseDirectory: ownDir,
            batchStorage: try TranscriptionBatchStorage(baseDirectory: ownDir),
            audioCompressor: { $0 },
            otherBuildDirectory: otherDir
        )
        XCTAssertEqual(storage.recordings.count, own)
        if expectedOther > 0 { try await waitForOtherBuildRows(storage, count: expectedOther) }
        return Library(storage: storage, ownDir: ownDir, otherDir: otherDir)
    }

    private func waitForOtherBuildRows(_ store: RecordingsLibraryStorage, count: Int) async throws {
        for _ in 0 ..< 500 where store.otherBuildRecordings.count != count {
            try await Task.sleep(nanoseconds: 10_000_000)
        }
        XCTAssertEqual(store.otherBuildRecordings.count, count)
    }

    // MARK: Values

    func test_libraryRecordings_equalsReference_onFixture() async throws {
        let library = try await makeLibrary(own: 300, other: 120, overlap: 10)
        let storage = library.storage
        let expected = ReferenceLibrary.libraryRecordings(own: storage.recordings, other: storage.otherBuildRecordings)
        XCTAssertEqual(storage.libraryRecordings, expected)
        XCTAssertEqual(storage.libraryRecordings.count, 300 + 120, "an id in both builds shows once")
        let shared = storage.recordings.prefix(10).map(\.id)
        for id in shared {
            XCTAssertEqual(storage.libraryRecordings.first { $0.id == id }?.title, storage.recordings.first { $0.id == id }?.title,
                           "the own row wins")
        }
        // A second read gives the same rows.
        XCTAssertEqual(storage.libraryRecordings, expected)
    }

    func test_libraryRecordings_withoutOtherBuild_isTheStoredOrder() async throws {
        let library = try await makeLibrary(own: 50)
        XCTAssertTrue(library.storage.otherBuildRecordings.isEmpty)
        XCTAssertEqual(library.storage.libraryRecordings, library.storage.recordings)
    }

    func test_usageStatRows_equalsReference_afterDeleteAndNeverRetention() async throws {
        let library = try await makeLibrary(own: 300)
        let storage = library.storage
        XCTAssertEqual(storage.usageStatRows,
                       ReferenceLibrary.usageStatRows(own: storage.recordings, archived: storage.archivedUsageStats))

        let deleted = Set(storage.recordings.prefix(20).map(\.id))
        XCTAssertTrue(storage.deleteRecordings(deleted))
        SettingsStorage.shared.dictationTranslationHistoryRetentionPolicy = .never
        for index in 0 ..< 5 {
            XCTAssertNil(storage.saveRecording(audioData: Data([1, 2, 3]), type: .voice, duration: Double(10 + index),
                                               transcriptionText: "never saved words \(index)"))
        }
        XCTAssertEqual(storage.recordings.count, 280)
        XCTAssertEqual(storage.archivedUsageStats.count, 25)
        XCTAssertEqual(storage.usageStatRows,
                       ReferenceLibrary.usageStatRows(own: storage.recordings, archived: storage.archivedUsageStats))
        XCTAssertEqual(storage.usageStatRows.count, 305)
    }

    func test_usageStatRow_textStatsMatchTheReference() {
        let samples: [String?] = [nil, "", "   \n\t", "one", " two  words ", "три слова тут", "a\u{00A0}b c\nd"]
        for text in samples {
            let row = UsageStatRow(id: UUID(), createdAt: Date(), type: .voice, durationSeconds: 1,
                                   transcriptionText: text, isYouTube: false)
            XCTAssertEqual(row.wordCount, ReferenceLibrary.wordCount(text), "\(String(describing: text))")
            XCTAssertEqual(row.hasReadableTranscript, ReferenceLibrary.hasReadableTranscript(text))
        }
    }

    func test_isOtherBuildRecording_matchesDefinition() async throws {
        let library = try await makeLibrary(own: 200, other: 80, overlap: 15)
        let storage = library.storage
        let otherIDs = Set(storage.otherBuildRecordings.map(\.id))
        let all = storage.recordings.map(\.id) + storage.otherBuildRecordings.map(\.id) + [UUID()]
        for id in all {
            XCTAssertEqual(storage.isOtherBuildRecording(id),
                           ReferenceLibrary.isOtherBuildRecording(id, own: storage.recordings, otherIDs: otherIDs))
        }
        XCTAssertEqual(all.filter(storage.isOtherBuildRecording).count, 80)
    }

    // MARK: Observation

    /// Registers a read of the two derived lists, as a view body does; true once either changes.
    private final class Fired: @unchecked Sendable { var value = false }

    private func track(_ storage: RecordingsLibraryStorage) -> Fired {
        let fired = Fired()
        withObservationTracking {
            _ = storage.libraryRecordings
            _ = storage.usageStatRows
        } onChange: {
            fired.value = true
        }
        return fired
    }

    private func assertFires(_ storage: RecordingsLibraryStorage, _ name: String,
                             _ mutation: () throws -> Void) rethrows {
        let fired = track(storage)
        try mutation()
        XCTAssertTrue(fired.value, "views see \(name)")
    }

    func test_viewsSeeEveryMutationKind() async throws {
        let library = try await makeLibrary(own: 40, other: 10)
        let storage = library.storage
        let ids = storage.recordings.map(\.id)

        assertFires(storage, "updateDetails") {
            XCTAssertTrue(storage.updateDetails(id: ids[0], title: "Renamed", description: "About"))
        }
        assertFires(storage, "updateOrganization") {
            XCTAssertTrue(storage.updateOrganization(id: ids[1]) { $0.tags = ["perf"] })
        }
        assertFires(storage, "updateStatusDetail") {
            storage.updateStatusDetail(id: ids[2], detail: "Waiting")
        }
        assertFires(storage, "completeTranscription") {
            storage.completeTranscription(id: ids[3], status: .transcribed, text: "fresh words here",
                                          segments: nil, kind: .cloud)
        }
        assertFires(storage, "deleteRecordings") {
            XCTAssertTrue(storage.deleteRecordings([ids[4]]))
        }
        assertFires(storage, "saveRecording(audioData:)") {
            XCTAssertNotNil(storage.saveRecording(audioData: Data([1, 2, 3]), type: .voice, duration: 3,
                                                  transcriptionText: "saved", forceSave: true))
        }
        assertFires(storage, "archiveUsageStats (retention Never)") {
            SettingsStorage.shared.dictationTranslationHistoryRetentionPolicy = .never
            XCTAssertNil(storage.saveRecording(audioData: Data([1]), type: .voice, duration: 2, transcriptionText: "gone"))
            SettingsStorage.shared.dictationTranslationHistoryRetentionPolicy = .forever
        }

        // The other build's library changed on disk; the reload lands on the main actor later.
        let otherDir = try XCTUnwrap(library.otherDir)
        let database = LibraryDatabase(url: otherDir.appendingPathComponent(LibraryDatabase.fileName))
        let otherRows = try database.load().recordings
        try database.sync(Array(otherRows.dropFirst()))
        database.close()
        let fired = track(storage)
        storage.reloadOtherBuildLibrary()
        for _ in 0 ..< 500 where !fired.value {
            try await Task.sleep(nanoseconds: 10_000_000)
        }
        XCTAssertTrue(fired.value, "views see reloadOtherBuildLibrary")
        XCTAssertEqual(storage.otherBuildRecordings.count, 9)
        XCTAssertEqual(storage.libraryRecordings,
                       ReferenceLibrary.libraryRecordings(own: storage.recordings, other: storage.otherBuildRecordings))
    }
}
