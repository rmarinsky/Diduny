@testable import Diduny
import XCTest

/// CAL-1 §5: an unchanged read changes nothing; reads and block passes follow `CalendarRefreshPolicy`.
@MainActor final class CalendarConnectionRefreshTests: XCTestCase {
    final class Box: @unchecked Sendable {
        var snapshot: ScheduledCalendarSnapshot
        var fails = false
        var reads = 0
        var passes = 0
        var passFailures: [Int] = []
        var now = Date(timeIntervalSince1970: 1_800_000_000)
        init(_ snapshot: ScheduledCalendarSnapshot) { self.snapshot = snapshot }
    }

    private static let calendars: [CalendarChoice] = [
        .init(id: "w", title: "Work", source: "me@work.com", sourceID: "work", sourceKind: .exchange),
        .init(id: "h", title: "Home", source: "iCloud", sourceID: "home", sourceKind: .iCloud)
    ]

    private func meeting(_ id: String, _ calendarID: String = "w", at start: Date) -> CalendarMeeting {
        CalendarMeeting(id: id, calendarID: calendarID, title: id, start: start, end: start.addingTimeInterval(1800))
    }

    private func makeConnection(_ box: Box) -> CalendarConnection {
        CalendarConnection(defaults: UserDefaults(suiteName: "CalendarRefresh-\(UUID())")!, authorize: { true },
                           read: { _ in
                               box.reads += 1
                               if box.fails { throw CocoaError(.fileReadUnknown) }
                               return box.snapshot
                           },
                           syncBlocks: { _ in
                               box.passes += 1
                               var result = CalendarBlockResult()
                               if !box.passFailures.isEmpty { result.failures = box.passFailures.removeFirst() }
                               return result
                           },
                           clock: { box.now })
    }

    private func settle(_ connection: CalendarConnection) async {
        for _ in 0 ..< 40 {
            await Task.yield()
            while connection.busy || connection.blockSyncing { await Task.yield() }
        }
    }

    /// Connected with both calendars selected and Busy blocks on; counters start after that.
    private func blockingConnection(_ box: Box) async -> CalendarConnection {
        let connection = makeConnection(box)
        await connection.connect()
        await settle(connection)
        connection.selectCalendar("w", selected: true)
        connection.selectCalendar("h", selected: true)
        await settle(connection)
        connection.answerBlockingOffer(enable: true)
        await settle(connection)
        XCTAssertTrue(connection.configuration.blocking)
        return connection
    }

    func testUnchangedSnapshotDoesNotReassignMeetingsOrRunBlocks() async {
        let box = Box(ScheduledCalendarSnapshot(calendars: Self.calendars, meetings: []))
        box.snapshot = ScheduledCalendarSnapshot(calendars: Self.calendars, meetings: [meeting("a", at: box.now.addingTimeInterval(7200))])
        let connection = await blockingConnection(box)
        defer { connection.disconnect() }
        var hooks = 0
        connection.onRefresh = { hooks += 1 }
        // The first read after the setup may still differ (selection); count from a settled state.
        await connection.refresh(); await settle(connection)
        let revision = connection.changeRevision, passes = box.passes, hooksBefore = hooks
        for step in 1 ... 3 {
            box.now = box.now.addingTimeInterval(240)
            let changed = await connection.refresh()
            await settle(connection)
            XCTAssertFalse(changed)
            XCTAssertEqual(connection.fetchedAt, box.now, "fetchedAt moves on every read (\(step))")
        }
        XCTAssertEqual(connection.changeRevision, revision)
        XCTAssertEqual(box.passes, passes)
        XCTAssertEqual(hooks, hooksBefore)
    }

    func testChangedSnapshotRunsOneBlockPassAndOneLinkerHook() async {
        let box = Box(ScheduledCalendarSnapshot(calendars: Self.calendars, meetings: []))
        let connection = await blockingConnection(box)
        defer { connection.disconnect() }
        await connection.refresh(); await settle(connection)
        var hooks = 0
        connection.onRefresh = { hooks += 1 }
        let passes = box.passes, revision = connection.changeRevision
        box.snapshot = ScheduledCalendarSnapshot(calendars: Self.calendars, meetings: [meeting("new", at: box.now.addingTimeInterval(3600))])
        let changed = await connection.refresh()
        await settle(connection)
        XCTAssertTrue(changed)
        XCTAssertEqual(box.passes, passes + 1)
        XCTAssertEqual(hooks, 1)
        XCTAssertEqual(connection.changeRevision, revision + 1)
        XCTAssertEqual(connection.meetings.map(\.id), ["new"])
    }

    func testDeselectingACalendarCountsAsAChange() async {
        let box = Box(ScheduledCalendarSnapshot(calendars: Self.calendars, meetings: [
            meeting("w1", "w", at: Date(timeIntervalSince1970: 1_800_003_600)), meeting("h1", "h", at: Date(timeIntervalSince1970: 1_800_003_600))
        ]))
        let connection = await blockingConnection(box)
        defer { connection.disconnect() }
        await connection.refresh(); await settle(connection)
        let passes = box.passes
        connection.selectCalendar("h", selected: false)
        await settle(connection)
        XCTAssertEqual(box.passes, passes + 1)
        XCTAssertEqual(connection.meetings.map(\.id), ["w1"])
    }

    func testTicksReadEvery240sWhenIdleAnd60sNearAMeeting() async {
        let box = Box(ScheduledCalendarSnapshot(calendars: Self.calendars, meetings: []))
        let connection = makeConnection(box)
        defer { connection.disconnect() }
        await connection.connect(); await settle(connection)
        connection.selectCalendar("w", selected: true)
        await settle(connection)
        connection.updatePreferences { $0.reminderMinutes = 5 }
        box.now = box.now.addingTimeInterval(300) // the connect read is old now
        let start = box.reads
        for _ in 0 ..< 40 { // 600 s
            await connection.tick(); await settle(connection)
            box.now = box.now.addingTimeInterval(15)
        }
        XCTAssertEqual(box.reads - start, 3, "t=0, 240, 480")

        // A meeting starts 5 min from now: reads every 60 s.
        box.snapshot = ScheduledCalendarSnapshot(calendars: Self.calendars, meetings: [meeting("soon", at: box.now.addingTimeInterval(300))])
        await connection.refresh(force: true); await settle(connection)
        let nearStart = box.reads
        for _ in 0 ..< 16 { // 240 s
            box.now = box.now.addingTimeInterval(15)
            await connection.tick(); await settle(connection)
        }
        XCTAssertEqual(box.reads - nearStart, 4)
    }

    func testFreshnessNeverLapsesDuringIdle() async {
        let box = Box(ScheduledCalendarSnapshot(calendars: Self.calendars, meetings: []))
        let connection = makeConnection(box)
        defer { connection.disconnect() }
        await connection.connect(); await settle(connection)
        for _ in 0 ..< 240 { // 3 600 s
            await connection.tick(); await settle(connection)
            XCTAssertTrue(connection.hasFreshSnapshot)
            box.now = box.now.addingTimeInterval(15)
        }
    }

    func testFailedPassRetriesAfter60s() async {
        let box = Box(ScheduledCalendarSnapshot(calendars: Self.calendars, meetings: []))
        let connection = await blockingConnection(box)
        defer { connection.disconnect() }
        box.passFailures = [1]
        await connection.refresh(force: true); await settle(connection)
        let afterFailed = box.passes
        var ticks = 0
        while box.passes == afterFailed, ticks < 20 {
            box.now = box.now.addingTimeInterval(15)
            await connection.tick(); await settle(connection)
            ticks += 1
        }
        XCTAssertEqual(ticks, 4, "the retry comes at the tick 60 s later")
        let afterRetry = box.passes
        ticks = 0
        while box.passes == afterRetry, ticks < 60 {
            box.now = box.now.addingTimeInterval(15)
            await connection.tick(); await settle(connection)
            ticks += 1
        }
        XCTAssertEqual(ticks, 40, "after a good pass the next comes after 600 s")
    }

    func testRefreshButtonForcesAPass() async {
        let box = Box(ScheduledCalendarSnapshot(calendars: Self.calendars, meetings: []))
        let connection = await blockingConnection(box)
        defer { connection.disconnect() }
        await connection.refresh(); await settle(connection)
        let passes = box.passes
        let changed = await connection.refresh(force: true)
        await settle(connection)
        XCTAssertTrue(changed)
        XCTAssertEqual(box.passes, passes + 1)
    }

    func testReadFailureThenSameSnapshotCountsAsChange() async {
        let box = Box(ScheduledCalendarSnapshot(calendars: Self.calendars, meetings: []))
        let connection = makeConnection(box)
        defer { connection.disconnect() }
        await connection.connect(); await settle(connection)
        await connection.refresh(); await settle(connection)
        let revision = connection.changeRevision
        box.fails = true
        await connection.refresh(); await settle(connection)
        XCTAssertNil(connection.fetchedAt)
        box.fails = false
        let changed = await connection.refresh()
        await settle(connection)
        XCTAssertTrue(changed)
        XCTAssertEqual(connection.changeRevision, revision + 1)
    }
}
