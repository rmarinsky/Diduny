import AppKit
@testable import Diduny
import Foundation
import Testing

/// Copy of `ClipboardPageModel.days(entries:filter:query:calendar:now:)` before CLIP-1 (commit 7370077b8d):
/// the oracle the cached paths are compared with.
@MainActor
enum ReferenceClipboard {
    static func days(entries: [ClipboardEntry], filter: ClipboardPageModel.Filter, query: String, calendar: Calendar,
                     now: Date) -> [ClipboardPageModel.Day] {
        let needle = query.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let visible = entries.filter { entry in
            filter.matches(entry) && (needle.isEmpty || ClipboardPageModel.searchText(for: entry).contains(needle))
        }
        let groups = Dictionary(grouping: visible) { calendar.startOfDay(for: $0.date) }
        return groups.keys.sorted(by: >).map { day in
            ClipboardPageModel.Day(id: day, title: ClipboardPageModel.dayTitle(day, calendar: calendar, now: now),
                                   entries: (groups[day] ?? []).sorted { $0.date > $1.date })
        }
    }

    static let apps = ["Ghostty", "Safari", "Slack", "Telegram", "Notes", nil]
    static let words = ["deploy", "release", "зустріч", "нотатки", "Café", "Cafe\u{301}", "copied in", "ssh", "🙂", "ІНША"]

    /// Deterministic entries of every kind, newest first.
    static func entries(count: Int, now: Date) -> [ClipboardEntry] {
        (0 ..< count).map { index in
            let kinds: [ClipboardEntry.Kind] = [.text, .diduny, .image, .files, .text]
            let kind = kinds[index % kinds.count]
            let text = "\(words[index % words.count]) \(index) \(words[(index * 7) % words.count])"
            var entry = ClipboardEntry(id: UUID(), date: now.addingTimeInterval(-Double(index) * 977), kind: kind,
                                       appName: apps[index % apps.count], text: kind == .image ? nil : (kind == .files ? nil : text),
                                       filePaths: kind == .files ? ["/tmp/\(text).txt"] : nil, signature: "\(index)")
            if kind == .diduny { entry.origin = index % 2 == 0 ? .dictated : .translated }
            if kind == .image { entry.pixelWidth = 100 + index; entry.pixelHeight = 50 }
            return entry
        }
    }

    static func queries(from entries: [ClipboardEntry], count: Int) -> [String] {
        let fixed = ["", " ", "copied in", "Ghostty", "slack", "зуст", "café", "cafe", "🙂", "screenshot", "image", "1"]
        let tails = entries.prefix(count).enumerated().map { index, entry -> String in
            let key = ClipboardPageModel.searchText(for: entry)
            let characters = Array(key)
            let length = 3 + index % 6
            let start = characters.count > length ? (index * 13) % (characters.count - length) : 0
            return String(characters[start ..< min(characters.count, start + length)])
        }
        return fixed + tails
    }
}

@MainActor
struct ClipboardSearchCharacterizationTests {
    /// C1: the static search and grouping are deterministic on generated entries (passes before CLIP-1).
    @Test func searchEquivalence_onGeneratedEntries() {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC")!
        let now = Date(timeIntervalSince1970: 1_800_000_000)
        let entries = ReferenceClipboard.entries(count: 5000, now: now)
        for query in ReferenceClipboard.queries(from: entries, count: 288) {
            for filter in ClipboardPageModel.Filter.allCases {
                let today = ClipboardPageModel.days(entries: entries, filter: filter, query: query, calendar: calendar, now: now)
                let reference = ReferenceClipboard.days(entries: entries, filter: filter, query: query, calendar: calendar, now: now)
                #expect(today == reference)
            }
        }
    }
}
