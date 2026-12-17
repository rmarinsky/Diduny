@testable import Diduny
import XCTest

/// CAL-1 §3.3: today's behaviour; CAL-1 changes the count to 1 and deletes this file
/// (replaced by `CalendarConnectionRefreshTests`).
@MainActor final class CalendarRefreshTodayTests: XCTestCase {
    func testEveryRefreshRunsOneBlockPassWhenBlockingIsOn() async {
        let snapshot = ScheduledCalendarSnapshot(calendars: [
            .init(id: "w", title: "Work", source: "me@work.com", sourceID: "work", sourceKind: .exchange),
            .init(id: "h", title: "Home", source: "iCloud", sourceID: "home", sourceKind: .iCloud)
        ], meetings: [])
        var passes = 0
        let connection = CalendarConnection(defaults: UserDefaults(suiteName: "CalendarRefreshToday-\(UUID())")!,
                                            authorize: { true }, read: { _ in snapshot },
                                            syncBlocks: { _ in passes += 1; return CalendarBlockResult() })
        defer { connection.disconnect() }
        await connection.connect()
        await settle(connection)
        connection.answerBlockingOffer(enable: true)
        await settle(connection)
        XCTAssertTrue(connection.configuration.blocking)
        let before = passes
        for _ in 0 ..< 3 {
            await connection.refresh()
            await settle(connection)
        }
        XCTAssertEqual(passes - before, 3)
    }

    private func settle(_ connection: CalendarConnection) async {
        for _ in 0 ..< 40 {
            await Task.yield()
            while connection.busy || connection.blockSyncing { await Task.yield() }
        }
    }
}
