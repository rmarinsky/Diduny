import XCTest
@testable import Diduny

/// CAL-4 safety net: what the remembered browser events do today.
final class BrowserEventMemoryTests: XCTestCase {
    private var calendar: Calendar = {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "Europe/Kyiv")!
        return calendar
    }()

    private func meeting(_ title: String, day: Int, hour: Int, minutes: Int = 30) -> CalendarMeeting {
        let start = calendar.date(from: DateComponents(year: 2026, month: 10, day: day, hour: hour))!
        return CalendarMeeting(id: "browser:w:\(start.timeIntervalSince1970):\(title)", calendarID: "browser:w", title: title,
                               start: start, end: start.addingTimeInterval(TimeInterval(minutes * 60)))
    }

    func testReplaceReplacesOnlyTheDaysPresentAndSorts() {
        var memory = BrowserEventMemory()
        memory.replace([meeting("B", day: 16, hour: 10), meeting("A", day: 16, hour: 10), meeting("C", day: 17, hour: 9)], calendar: calendar)
        XCTAssertEqual(memory.stored().map(\.title), ["A", "B", "C"])
        memory.replace([meeting("D", day: 16, hour: 8)], calendar: calendar)
        XCTAssertEqual(memory.stored().map(\.title), ["D", "C"])
    }

    func testAddKeepsExistingRowsAndSkipsKnownIDs() {
        var memory = BrowserEventMemory()
        memory.replace([meeting("A", day: 16, hour: 10)], calendar: calendar)
        memory.add([meeting("A", day: 16, hour: 10), meeting("B", day: 16, hour: 9)], calendar: calendar)
        XCTAssertEqual(memory.stored().map(\.title), ["B", "A"])
    }

    func testRestoreDropsEverythingElse() {
        var memory = BrowserEventMemory()
        memory.replace([meeting("A", day: 16, hour: 10)], calendar: calendar)
        memory.restore([meeting("Z", day: 20, hour: 10)], calendar: calendar)
        XCTAssertEqual(memory.stored().map(\.title), ["Z"])
    }

    func testOverlappingUsesStartBeforeToAndEndAfterFrom() {
        var memory = BrowserEventMemory()
        memory.replace([meeting("A", day: 16, hour: 10), meeting("B", day: 16, hour: 12)], calendar: calendar)
        let a = meeting("A", day: 16, hour: 10)
        XCTAssertEqual(memory.overlapping(from: a.end, to: a.end.addingTimeInterval(3600)).map(\.title), [])
        XCTAssertEqual(memory.overlapping(from: a.end.addingTimeInterval(-1), to: a.end).map(\.title), ["A"])
        XCTAssertEqual(memory.overlapping(from: .distantPast, to: .distantFuture).map(\.title), ["A", "B"])
    }

    func testEqualMemoriesCompareEqual() {
        var first = BrowserEventMemory(), second = BrowserEventMemory()
        first.replace([meeting("A", day: 16, hour: 10)], calendar: calendar)
        second.replace([meeting("A", day: 16, hour: 10)], calendar: calendar)
        XCTAssertEqual(first, second)
        second.add([meeting("B", day: 16, hour: 11)], calendar: calendar)
        XCTAssertNotEqual(first, second)
    }
}
