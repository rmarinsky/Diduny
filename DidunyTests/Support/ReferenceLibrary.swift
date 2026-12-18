@testable import Diduny
import Foundation

/// Verbatim copies of the library getters as they were before LIB-0 (commit 7370077b8d,
/// `RecordingsLibraryStorage.swift:74-93` and `Recording.swift:504-513`). The caching tests compare
/// the storage against these, so a memo can never change what the views show.
enum ReferenceLibrary {
    static func libraryRecordings(own recordings: [Recording], other otherBuildRecordings: [Recording]) -> [Recording] {
        guard !otherBuildRecordings.isEmpty else { return recordings }
        let ownIDs = Set(recordings.map(\.id))
        return (recordings + otherBuildRecordings.filter { !ownIDs.contains($0.id) })
            .sorted { $0.createdAt > $1.createdAt }
    }

    static func isOtherBuildRecording(_ id: UUID, own recordings: [Recording], otherIDs: Set<UUID>) -> Bool {
        otherIDs.contains(id) && !recordings.contains { $0.id == id }
    }

    static func usageStatRows(own recordings: [Recording], archived archivedUsageStats: [UsageStatRow]) -> [UsageStatRow] {
        let savedIDs = Set(recordings.map(\.id))
        return recordings.map(usageStatRow(recording:)) + archivedUsageStats.filter { !savedIDs.contains($0.id) }
    }

    /// Today's `UsageStatRow.init(recording:)`: the memberwise init that splits the transcript.
    static func usageStatRow(recording: Recording) -> UsageStatRow {
        UsageStatRow(id: recording.id, createdAt: recording.createdAt, type: recording.type,
                     durationSeconds: recording.durationSeconds, transcriptionText: recording.transcriptionText,
                     isYouTube: recording.isYouTubeVideo)
    }

    /// Today's word count and readable flag (`Recording.swift:510-512`), for checking the shared helper.
    static func wordCount(_ text: String?) -> Int { text?.split(whereSeparator: \.isWhitespace).count ?? 0 }
    static func hasReadableTranscript(_ text: String?) -> Bool {
        !(text?.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ?? true)
    }
}
