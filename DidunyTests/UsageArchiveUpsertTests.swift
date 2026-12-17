@testable import Diduny
import XCTest

/// LIB-3 (archive part): the usage archive upsert keeps order and replace rules; word counts stay the
/// definition the statistics use. The first two tests and the word-count test pass before LIB-3.
@MainActor
final class UsageArchiveUpsertTests: XCTestCase {
    private var root: URL!

    override func setUp() async throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent("UsageArchiveUpsert-\(UUID().uuidString)")
    }

    override func tearDown() async throws {
        try? FileManager.default.removeItem(at: root)
    }

    private func row(_ id: UUID = UUID(), words: String = "a b") -> UsageStatRow {
        UsageStatRow(id: id, createdAt: Date(timeIntervalSince1970: 1_800_000_000), type: .voice, durationSeconds: 3,
                     transcriptionText: words, isYouTube: false)
    }

    private func storage(at dir: URL? = nil) -> RecordingsLibraryStorage {
        let dir = dir ?? root!
        return RecordingsLibraryStorage(baseDirectory: dir, batchStorage: try? TranscriptionBatchStorage(baseDirectory: dir),
                                        audioCompressor: { $0 })
    }

    /// Today's loop (`firstIndex` per row), the reference.
    private func referenceUpsert(_ archive: [UsageStatRow], _ rows: [UsageStatRow]) -> [UsageStatRow] {
        var updated = archive
        for row in rows {
            if let index = updated.firstIndex(where: { $0.id == row.id }) { updated[index] = row } else { updated.append(row) }
        }
        return updated
    }

    /// Archive [a, b, c], upsert [b', d] → [a, b', c, d]; also on disk after a reload.
    func test_archiveUpsert_orderAndReplace() {
        let store = storage()
        let a = row(), b = row(), c = row(), d = row()
        XCTAssertTrue(store.archiveUsageStats([a, b, c]))
        let changedB = row(b.id, words: "one two three")
        XCTAssertTrue(store.archiveUsageStats([changedB, d]))
        XCTAssertEqual(store.archivedUsageStats, [a, changedB, c, d])
        XCTAssertEqual(storage().archivedUsageStats, [a, changedB, c, d])
    }

    func test_archiveUpsert_sameNewIdTwice_appendsThenReplaces() {
        let store = storage()
        let first = row(), x1 = row(), x2 = row(x1.id, words: "later")
        XCTAssertTrue(store.archiveUsageStats([first]))
        XCTAssertTrue(store.archiveUsageStats([x1, x2]))
        XCTAssertEqual(store.archivedUsageStats, referenceUpsert([first], [x1, x2]))
    }

    /// Word count = split on `Character.isWhitespace`; readable = non-empty after trimming, on 3 000 fixture rows and
    /// adversarial whitespace (no-break space, line separator, tabs).
    func test_usageStatRows_wordCounts_equalReference_onFixture() throws {
        let dir = root.appendingPathComponent("fixture")
        try LibraryFixture.write(into: dir, recordings: 3000, seed: 7)
        let store = storage(at: dir)
        func reference(_ text: String?) -> (Int, Bool) {
            (text?.split(whereSeparator: \.isWhitespace).count ?? 0,
             !(text?.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ?? true))
        }
        let rows = Dictionary(store.usageStatRows.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
        XCTAssertEqual(store.recordings.count, 3000)
        for recording in store.recordings {
            let stats = try XCTUnwrap(rows[recording.id])
            let expected = reference(recording.transcriptionText)
            XCTAssertEqual(stats.wordCount, expected.0)
            XCTAssertEqual(stats.hasReadableTranscript, expected.1)
        }
        let edges: [String?] = [nil, "", " ", "a\u{00A0}b", "a\u{2028}b", "\ta\t\tb\n", "\u{00A0}", "\u{2028}", "слово  ще"]
        for text in edges {
            let edge = UsageStatRow(id: UUID(), createdAt: Date(), type: .voice, durationSeconds: 1, transcriptionText: text,
                                    isYouTube: false)
            let expected = reference(text)
            XCTAssertEqual(edge.wordCount, expected.0, String(describing: text))
            XCTAssertEqual(edge.hasReadableTranscript, expected.1, String(describing: text))
        }
    }

    /// LIB-3: 2 000 upserts into 20 000 archived rows give the reference result; the time is printed (not a gate).
    func test_archiveUpsert_isLinear() {
        let store = storage()
        let archive = (0 ..< 20000).map { _ in row() }
        XCTAssertTrue(store.archiveUsageStats(archive))
        let upserts = archive.enumerated().filter { $0.offset % 20 == 0 }.map { row($0.element.id, words: "changed \($0.offset)") }
            + (0 ..< 1000).map { _ in row() }
        let expected = referenceUpsert(archive, upserts)
        let elapsed = ContinuousClock().measure { XCTAssertTrue(store.archiveUsageStats(upserts)) }
        XCTAssertEqual(store.archivedUsageStats, expected)
        print("PERF LIB-3 upsert 2000 rows into 20000: \(elapsed)")
    }
}
