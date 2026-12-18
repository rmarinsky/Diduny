@testable import Diduny
import XCTest

/// Queries for the LIB-1a search tests: pieces of the fixture's own text in several cases, plus an
/// adversarial set (accents, combining marks, Cyrillic, blanks, separators).
enum LibrarySearchQueries {
    static let adversarial: [String] = [
        "café", "Cafe\u{301}", "и", "й", "и\u{306}", "  зуст ", "ЗУСТРІЧ", "\u{0}", "a\u{0}b", "", "   ", "\n",
        "Ü", "straße", "STRASSE", "🙂", "-", "[01:05]"
    ]

    static func generated(from rows: [Recording], count: Int = 1000, seed: UInt64 = 99) -> [String] {
        var state = seed
        func next() -> UInt64 {
            state &+= 0x9E37_79B9_7F4A_7C15
            var z = state
            z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
            z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
            return z ^ (z >> 31)
        }
        let texts = rows.compactMap { $0.transcriptionText ?? $0.title }.filter { $0.count > 10 }
        guard !texts.isEmpty else { return [] }
        return (0 ..< count).map { index in
            let text = Array(texts[Int(next() % UInt64(texts.count))])
            let length = 2 + Int(next() % 7)
            let start = Int(next() % UInt64(max(1, text.count - length)))
            let piece = String(text[start ..< min(text.count, start + length)])
            switch index % 3 {
            case 0: return piece
            case 1: return piece.uppercased()
            default: return " " + piece.capitalized + "\n"
            }
        }
    }
}

/// LIB-1a safety net: the search rule on fixture rows is deterministic. Passes before LIB-1a; the fix
/// tests compare the new search against `matchesSearch` itself, so no golden file is needed.
@MainActor
final class LibrarySearchCharacterizationTests: XCTestCase {
    func test_matchesSearch_isStable_onFixtureQueries() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("LibrarySearchChar-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: dir) }
        try LibraryFixture.write(into: dir, recordings: 300, seed: 21)
        var rows = try XCTUnwrap(LibraryDatabase.readRecordings(in: dir))
        // The hand-made rows: fixture rows whose own text has none of the pinned words, moved to the front.
        let plain = rows.indices.filter { index in
            let text = rows[index].searchableText
            return !text.contains("й") && !text.contains("зустріч") && !text.contains("caf")
        }.prefix(3)
        XCTAssertEqual(plain.count, 3)
        for (slot, index) in plain.enumerated() { rows.swapAt(slot, index) }
        rows[0].title = "Café meeting"
        rows[1].title = "Cafe\u{301} decomposed"
        rows[2].title = "Зустріч й и\u{306}"
        let queries = LibrarySearchQueries.generated(from: rows, count: 300) + LibrarySearchQueries.adversarial
        // `matchesSearch` is `searchableText(_:matches:)` over the row's `searchableText`; building that text once
        // per row keeps the 1 000-query run fast. A slice of the queries also goes through `matchesSearch` itself.
        let texts = rows.map(\.searchableText)
        func run() -> [Set<UUID>] {
            queries.map { query in Set(rows.indices.filter { Recording.searchableText(texts[$0], matches: query) }.map { rows[$0].id }) }
        }
        let first = run()
        XCTAssertEqual(first, run())
        for (index, query) in queries.enumerated() where index % 25 == 0 {
            XCTAssertEqual(Set(rows.filter { $0.matchesSearch(query) }.map(\.id)), first[index], query)
        }

        // Pins today's answers for the hand-made rows (the test records, it does not judge).
        let ids = (rows[0].id, rows[1].id, rows[2].id)
        func hits(_ query: String) -> Set<UUID> { Set(rows.prefix(3).filter { $0.matchesSearch(query) }.map(\.id)) }
        XCTAssertEqual(hits("café"), [ids.0, ids.1], "canonical equivalence: é and e + combining acute are one Character")
        XCTAssertEqual(hits("зустріч"), [ids.2])
        XCTAssertEqual(hits(""), [ids.0, ids.1, ids.2])
        XCTAssertEqual(hits("  \n"), [ids.0, ids.1, ids.2])
        XCTAssertEqual(hits("и\u{306}"), [ids.2], "и + breve equals й as a Character")
    }
}
