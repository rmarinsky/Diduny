@testable import Diduny
import XCTest

/// CAL-1 §5: when the calendar is read and Busy blocks are planned again.
final class CalendarRefreshPolicyTests: XCTestCase {
    private let now = Date(timeIntervalSince1970: 1_800_000_000)

    private func meeting(startIn start: TimeInterval, endIn end: TimeInterval) -> CalendarMeeting {
        CalendarMeeting(id: UUID().uuidString, calendarID: "w", title: "m",
                        start: now.addingTimeInterval(start), end: now.addingTimeInterval(end))
    }

    func testFarIntervalWhenNoMeetingIsNear() {
        XCTAssertEqual(CalendarRefreshPolicy.readInterval([], now: now, reminderMinutes: 5), 240)
        XCTAssertEqual(CalendarRefreshPolicy.readInterval([meeting(startIn: 3600, endIn: 7200)], now: now, reminderMinutes: 5), 240)
        XCTAssertEqual(CalendarRefreshPolicy.readInterval([meeting(startIn: -7200, endIn: -3600)], now: now, reminderMinutes: 5), 240,
                       "a finished meeting is not near")
    }

    func testNearIntervalForARunningMeeting() {
        XCTAssertEqual(CalendarRefreshPolicy.readInterval([meeting(startIn: -600, endIn: 1200)], now: now, reminderMinutes: 5), 60)
    }

    func testNearIntervalWithinReminderLeadPlusTwoMinutes() {
        XCTAssertEqual(CalendarRefreshPolicy.readInterval([meeting(startIn: 360, endIn: 2160)], now: now, reminderMinutes: 5), 60)
        XCTAssertEqual(CalendarRefreshPolicy.readInterval([meeting(startIn: 480, endIn: 2280)], now: now, reminderMinutes: 5), 240)
    }

    func testReadDue() {
        XCTAssertTrue(CalendarRefreshPolicy.readDue(fetchedAt: nil, now: now, interval: 60))
        XCTAssertFalse(CalendarRefreshPolicy.readDue(fetchedAt: now.addingTimeInterval(-59), now: now, interval: 60))
        XCTAssertTrue(CalendarRefreshPolicy.readDue(fetchedAt: now.addingTimeInterval(-60), now: now, interval: 60))
        XCTAssertTrue(CalendarRefreshPolicy.readDue(fetchedAt: now.addingTimeInterval(10), now: now, interval: 60), "clock moved back")
    }

    func testBlockPassDue() {
        XCTAssertTrue(CalendarRefreshPolicy.blockPassDue(lastPass: nil, lastPassFailed: false, now: now))
        XCTAssertTrue(CalendarRefreshPolicy.blockPassDue(lastPass: now.addingTimeInterval(-60), lastPassFailed: true, now: now))
        XCTAssertFalse(CalendarRefreshPolicy.blockPassDue(lastPass: now.addingTimeInterval(-599), lastPassFailed: false, now: now))
        XCTAssertTrue(CalendarRefreshPolicy.blockPassDue(lastPass: now.addingTimeInterval(-600), lastPassFailed: false, now: now))
        XCTAssertTrue(CalendarRefreshPolicy.blockPassDue(lastPass: now.addingTimeInterval(5), lastPassFailed: false, now: now))
    }

    func testFarIntervalStaysInsideFreshnessRule() {
        XCTAssertLessThan(CalendarRefreshPolicy.farInterval + 15, 300)
    }
}
