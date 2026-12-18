import Foundation

/// When the calendar is read and when Busy blocks are planned again (CAL-1). Pure; times come from the caller.
enum CalendarRefreshPolicy {
    /// A meeting is near or running.
    static let nearInterval: TimeInterval = 60
    /// Inside the 300 s freshness rule with a 15 s tick to spare.
    static let farInterval: TimeInterval = 240
    /// After a pass with failures ("Diduny will try again in a minute").
    static let blockRetry: TimeInterval = 60
    /// No store notification came (D-26): blocks weeks ahead still settle.
    static let blockFallback: TimeInterval = 600

    /// A selected meeting runs now or starts within the reminder lead + 2 minutes.
    static func meetingIsNear(_ meetings: [CalendarMeeting], now: Date, reminderMinutes: Int) -> Bool {
        let horizon = now.addingTimeInterval(TimeInterval((reminderMinutes + 2) * 60))
        return meetings.contains { $0.end > now && $0.start <= horizon }
    }

    static func readInterval(_ meetings: [CalendarMeeting], now: Date, reminderMinutes: Int) -> TimeInterval {
        meetingIsNear(meetings, now: now, reminderMinutes: reminderMinutes) ? nearInterval : farInterval
    }

    /// nil `fetchedAt`, or the clock moved back, also counts as due.
    static func readDue(fetchedAt: Date?, now: Date, interval: TimeInterval) -> Bool {
        guard let fetchedAt else { return true }
        let age = now.timeIntervalSince(fetchedAt)
        return age < 0 || age >= interval
    }

    static func blockPassDue(lastPass: Date?, lastPassFailed: Bool, now: Date) -> Bool {
        guard let lastPass else { return true }
        let age = now.timeIntervalSince(lastPass)
        return age < 0 || age >= (lastPassFailed ? blockRetry : blockFallback)
    }
}
