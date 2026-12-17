import Foundation

/// Stops store-triggered Busy block passes for 30 min when passes keep writing, as when a calendar
/// server rewrites the blocks Diduny saved and each save starts the next pass (CAL-2).
/// Setting changes, Refresh, wake and the 600 s fallback pass are not paused.
struct CalendarBlockLoopGuard {
    static let window: TimeInterval = 300
    static let limit = 5
    static let pause: TimeInterval = 1800

    private(set) var writingPasses: [Date] = []
    private(set) var pausedUntil: Date?

    /// Records one finished pass. Returns true when this record turned the pause on (log it once).
    mutating func record(applied: Int, at now: Date) -> Bool {
        writingPasses.removeAll { now.timeIntervalSince($0) > Self.window }
        guard applied > 0 else { return false }
        writingPasses.append(now)
        guard writingPasses.count >= Self.limit, pausedUntil.map({ now >= $0 }) ?? true else { return false }
        pausedUntil = now.addingTimeInterval(Self.pause)
        writingPasses = []
        return true
    }

    func allowsStoreTriggeredPass(now: Date) -> Bool { pausedUntil.map { now >= $0 } ?? true }
}
