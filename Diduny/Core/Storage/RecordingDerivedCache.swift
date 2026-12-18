import Foundation

/// Values the library derives from a row's text, kept between reads (LIB-0,
/// docs/specs/perf/04-library-notes-pages.md). An entry stores the value it was made from and is
/// used only while that value is unchanged: `String` and `Recording` equality look at buffer
/// identity first, so a row that did not change costs O(1); a row rebuilt from disk is compared once.
/// Nothing here is written to disk.
@MainActor
final class RecordingDerivedCache {
    typealias TextStats = UsageStatRow.TextStats

    private struct StatsEntry {
        let text: String?
        let stats: TextStats
    }

    private struct KeyEntry {
        let row: Recording
        let key: String
    }

    private var stats: [UUID: StatsEntry] = [:]
    private var keys: [UUID: KeyEntry] = [:]

    #if DEBUG
        /// How many values were computed (not reused), for tests.
        private(set) var builds = (stats: 0, keys: 0)
    #endif

    /// `UsageStatRow.textStats(r.transcriptionText)`, computed once per text.
    func textStats(for recording: Recording) -> TextStats {
        if let entry = stats[recording.id], entry.text == recording.transcriptionText { return entry.stats }
        let value = UsageStatRow.textStats(recording.transcriptionText)
        stats[recording.id] = StatsEntry(text: recording.transcriptionText, stats: value)
        #if DEBUG
            builds.stats += 1
        #endif
        return value
    }

    /// `recording.searchableText`, computed once per row value.
    func searchKey(for recording: Recording) -> String {
        if let entry = keys[recording.id], entry.row == recording { return entry.key }
        let value = recording.searchableText
        keys[recording.id] = KeyEntry(row: recording, key: value)
        #if DEBUG
            builds.keys += 1
        #endif
        return value
    }

    /// Stats computed elsewhere (off the main actor at load); used only while the text matches.
    func seed(textStats seeded: [UUID: (text: String?, stats: TextStats)]) {
        for (id, entry) in seeded { stats[id] = StatsEntry(text: entry.text, stats: entry.stats) }
    }

    /// Search keys hold a copy of every row; drop them when the Recordings page closes.
    func releaseSearchKeys() {
        keys = [:]
    }

    /// Forgets rows that are gone.
    func prune(keeping ids: Set<UUID>) {
        stats = stats.filter { ids.contains($0.key) }
        keys = keys.filter { ids.contains($0.key) }
    }

    var statsCount: Int { stats.count }
}
