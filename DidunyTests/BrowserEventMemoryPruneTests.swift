import ApplicationServices
import XCTest
@testable import Diduny

/// CAL-4: old days are dropped; an unchanged read writes nothing.
@MainActor
final class BrowserEventMemoryPruneTests: XCTestCase {
    private var calendar: Calendar = {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "Europe/Kyiv")!
        return calendar
    }()

    private func meeting(_ title: String, _ start: Date) -> CalendarMeeting {
        CalendarMeeting(id: "browser:w:\(start.timeIntervalSince1970):\(title)", calendarID: "browser:w", title: title,
                        start: start, end: start.addingTimeInterval(1800))
    }

    func testPruneDropsOnlyOlderDays() {
        let now = calendar.date(from: DateComponents(year: 2026, month: 12, day: 17, hour: 12))!
        let cutoff = BrowserEventMemory.pruneCutoff(now: now, calendar: calendar)
        var memory = BrowserEventMemory()
        memory.replace([meeting("old", cutoff.addingTimeInterval(-3600)), meeting("kept", cutoff.addingTimeInterval(3600)),
                        meeting("today", now)], calendar: calendar)
        XCTAssertTrue(memory.prune(before: cutoff))
        XCTAssertEqual(memory.stored().map(\.title), ["kept", "today"])
        XCTAssertFalse(memory.prune(before: cutoff))
        XCTAssertLessThanOrEqual(cutoff, calendar.date(byAdding: .day, value: -30, to: calendar.startOfDay(for: now))!)
    }

    func testAnUnchangedReadDoesNotRewriteTheFile() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent("BrowserMemory-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: directory) }
        let isolated = IsolatedSettings("BrowserMemoryPrune")
        let connection = BrowserCalendarConnection(directory: directory, settings: isolated.settings)
        defer { connection.stop() }
        connection.saved = SavedConnection(browserID: "com.google.Chrome", profileName: "Work",
                                           calendarURL: URL(string: "https://calendar.google.com/calendar/r/week")!)
        let date = DateFormatter()
        date.locale = Locale(identifier: "en_US_POSIX")
        date.dateFormat = "d MMMM yyyy"
        let day = date.string(from: Date())
        let event = VisibleEvent(title: "Standup", displayedTime: "9:00 – 9:30", displayedDate: day, cancelled: false)
        let snapshot = CalendarSnapshot(provider: .google, readAt: Date(), events: [event], meetingLinks: [])
        let target = BrowserTarget(window: AXUIElementCreateApplication(getpid()), pid: getpid(),
                                   url: URL(string: "https://calendar.google.com/calendar/r/week")!)
        let read = BrowserReadResult(target: target, snapshot: snapshot, inspectedNodes: 10, eventCandidates: 1, incomplete: false)
        var changes = 0
        connection.onMeetingsChanged = { changes += 1 }
        XCTAssertTrue(connection.remember(read))
        XCTAssertEqual(changes, 1)
        let file = ConnectionStore(directory: directory).meetingsFile
        let first = try file.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate
        XCTAssertNotNil(first)
        Thread.sleep(forTimeInterval: 0.05)
        XCTAssertFalse(connection.remember(read))
        XCTAssertEqual(changes, 1, "an equal read reloads nothing")
        var url = file
        url.removeCachedResourceValue(forKey: .contentModificationDateKey)
        let second = try url.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate
        XCTAssertEqual(first, second)
    }
}
