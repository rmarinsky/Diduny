import Foundation

/// Performance changes that wait for an owner decision (docs/specs/perf/04-library-notes-pages.md).
/// Each is off by default; with it off the app reads, writes and creates exactly what it did before.
/// No settings UI: set with `defaults write <bundle id> <key> -bool YES` and relaunch (read once at launch).
extension SettingsStorage {
    enum PerfFlagKey {
        /// LIB-3: word counts stored in `recording_stats` side tables of `library.sqlite`.
        static let storedWordCounts = "perfStoredWordCounts"
        /// NOTE-1 part B: checkbox ticks in `notes.json` written up to 0.5 s later (decision P-04-2).
        static let debouncedNoteWrites = "perfDebouncedNoteWrites"
    }

    /// LIB-3 (waiting for the owner): keep each recording's word count in side tables of `library.sqlite`
    /// (`derived_dirty`, `recording_stats`, five triggers), so the first Overview read after launch does not
    /// split every transcript. Off: no table or trigger is created.
    var perfStoredWordCounts: Bool {
        get { defaults.bool(forKey: PerfFlagKey.storedWordCounts) }
        set { defaults.set(newValue, forKey: PerfFlagKey.storedWordCounts) }
    }

    /// NOTE-1 part B (waiting for the owner, P-04-2): a notes checkbox tick reaches `notes.json` up to 0.5 s later,
    /// one write per burst of ticks. A crash within that window loses the tick (never a note). Off: each tick is
    /// written before the checkbox returns, as before.
    var perfDebouncedNoteWrites: Bool {
        get { defaults.bool(forKey: PerfFlagKey.debouncedNoteWrites) }
        set { defaults.set(newValue, forKey: PerfFlagKey.debouncedNoteWrites) }
    }
}
