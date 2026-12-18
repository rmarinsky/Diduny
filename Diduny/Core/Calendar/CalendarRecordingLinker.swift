import Foundation

/// Links meeting recordings, including ones made before the calendar was connected, to the
/// calendar events they overlap. Runs after calendar reads; each recording is tried once per
/// calendar selection, reading only the time around it.
@MainActor final class CalendarRecordingLinker {
    /// Recordings already tried, with their start, so a calendar change retries only recent ones (CAL-2).
    private var attempted: [UUID: Date] = [:]
    private var selection = ""
    private var running = false

    func run(storage: RecordingsLibraryStorage, connection: CalendarConnection) async {
        guard !running, connection.configuration.connected, connection.configuration.eventDetails,
              !connection.configuration.selected.isEmpty else { return }
        let key = connection.configuration.selected.sorted().joined(separator: ",")
        if key != selection { attempted = [:]; selection = key }
        let pending = Self.pending(in: storage).filter { attempted[$0.id] == nil }
        guard !pending.isEmpty else { return }
        running = true
        defer { running = false }
        var events: [CalendarMeeting] = []
        for window in Self.windows(pending) {
            guard let found = try? await connection.readMeetings(from: window.start.addingTimeInterval(-3600),
                                                                 to: window.end.addingTimeInterval(3600)) else { return }
            events += found
        }
        var matches: [UUID: CalendarRecordingMatch] = [:]
        for recording in pending {
            matches[recording.id] = CalendarMeeting.match(recordingStart: recording.start, recordingEnd: recording.end, events: events)
        }
        if storage.applyCalendarMatches(matches) { attempted.merge(pending.map { ($0.id, $0.start) }) { $1 } }
    }

    /// Events were added or moved: recordings that matched nothing may match now.
    func calendarChanged() { attempted = [:] }

    /// Events were added or moved: recordings that started at `since` or later are tried again.
    /// Older ones wait for the next launch or calendar selection change (D-25).
    func calendarChanged(since: Date) { attempted = attempted.filter { $0.value < since } }

    /// Unlinked, finished meeting recordings that are not waiting for the person to choose an event.
    private static func pending(in storage: RecordingsLibraryStorage) -> [(id: UUID, start: Date, end: Date)] {
        storage.recordings.compactMap { recording in
            guard recording.type.isMeetingLike, recording.calendarMeeting == nil, recording.calendarLinkDeclined != true,
                  recording.calendarCandidates?.isEmpty != false,
                  !recording.status.isInProgressCapture, let end = recording.resolvedEndedAt, end > recording.createdAt
            else { return nil }
            return (recording.id, recording.createdAt, end)
        }
    }

    /// Recordings less than a day apart share one calendar read.
    private static func windows(_ recordings: [(id: UUID, start: Date, end: Date)]) -> [(start: Date, end: Date)] {
        var windows: [(start: Date, end: Date)] = []
        for recording in recordings.sorted(by: { $0.start < $1.start }) {
            if let last = windows.last, recording.start.timeIntervalSince(last.end) < 86400 {
                windows[windows.count - 1].end = max(last.end, recording.end)
            } else {
                windows.append((recording.start, recording.end))
            }
        }
        return windows
    }
}
