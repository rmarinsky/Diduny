import XCTest
@testable import Diduny

/// CAL-4 safety net: 20 labels from Google (uk/en) and Outlook, 12/24 h, AM/PM, overnight, cancelled and
/// garbage give the same events and the same times as the parser before CAL-4 (`ReferenceBrowserCalendar`).
final class BrowserCalendarParsingGoldenTests: XCTestCase {
    static let google = URL(string: "https://calendar.google.com/calendar/u/0/r/week/2026/10/12")!
    static let outlook = URL(string: "https://outlook.office.com/calendar/view/workweek")!

    static let googleLabels = [
        "17:00 – 18:30, Planning, part 2, Персональне, Прийнято, Місце: Private address, 21 жовтня 2026",
        "9:00 – 9:30, Стендап, Календар: Робочий, 1 березня 2027",
        "23:30 – 00:30, Нічний реліз, Персональне, 31 грудня 2026",
        "10:00 AM – 11:00 AM, Weekly sync, Calendar: Work, Accepted, 5 November 2026",
        "11:30 AM – 12:15 PM, Lunch & learn, Personal, 6 November 2026",
        "12:00 AM – 1:00 AM, Midnight check, Personal, 7 November 2026",
        "Скасовано: 14:00 – 15:00, Демо, Персональне, 8 листопада 2026",
        "14:00 – 15:00, Скасовано: Демо, Персональне, 8 листопада 2026",
        "8:05 − 8:50, Minus sign, Personal, 9 November 2026",
        "7:00 - 7:30, Hyphen, Calendar: Home, 10 November 2026",
        "Наступний період",
        "17:00 – 18:30, No calendar label, 21 жовтня 2026",
        "25:00 – 26:00, Bad hour, Personal, 11 November 2026"
    ]

    static let outlookLabels = [
        "Design review, 11:30 to 11:45, Friday, October 16, 2026, By A Person, Busy",
        "Canceled: Design review, 11:30 to 11:45, Friday, October 16, 2026, By A Person, Free, Exception to recurring event",
        "Cancelled: Retro, 4:00 PM to 5:00 PM, Monday, October 19, 2026",
        "Velocity Build Showcase, 1:30 PM to 2:00 PM, Friday, October 16, 2026",
        "Late call, 11:00 PM to 12:30 AM, Tuesday, October 20, 2026, Busy",
        "Not a date, 10:00 to 11:00, Someday, October 20, 2026",
        "Garbage without commas"
    ]

    private func calendar(_ locale: String) -> Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "Europe/Kyiv")!
        calendar.locale = Locale(identifier: locale)
        return calendar
    }

    private func nodes(_ labels: [String]) -> [PageNode] { labels.map { PageNode(role: "AXButton", label: $0) } }

    func testParsingGoldenTable() throws {
        XCTAssertEqual(Self.googleLabels.count + Self.outlookLabels.count, 20)
        for (url, labels, provider) in [(Self.google, Self.googleLabels, CalendarProvider.google),
                                        (Self.outlook, Self.outlookLabels, CalendarProvider.microsoft)] {
            let events = try CalendarExtraction.read(approved: true, pageURL: url) { nodes(labels) }.events
            XCTAssertEqual(events, labels.compactMap { ReferenceBrowserCalendar.event(from: $0, provider: provider) })
            XCTAssertFalse(events.isEmpty)
            for locale in ["uk_UA", "en_US"] {
                let calendar = calendar(locale)
                for event in events {
                    let shipped = BrowserCalendarMeetings.range(dateText: event.displayedDate, timeText: event.displayedTime, calendar: calendar)
                    let reference = ReferenceBrowserCalendar.range(dateText: event.displayedDate, timeText: event.displayedTime, calendar: calendar)
                    XCTAssertEqual(shipped?.start, reference?.start, "\(event.title) \(locale)")
                    XCTAssertEqual(shipped?.end, reference?.end, "\(event.title) \(locale)")
                }
            }
        }
    }

    func testKnownRowsKeepTheirTimes() throws {
        let calendar = calendar("uk_UA")
        let overnight = try XCTUnwrap(BrowserCalendarMeetings.range(dateText: "31 грудня 2026", timeText: "23:30 – 00:30", calendar: calendar))
        XCTAssertEqual(overnight.end.timeIntervalSince(overnight.start), 3600)
        XCTAssertEqual(calendar.component(.day, from: overnight.end), 1)
        let pm = try XCTUnwrap(BrowserCalendarMeetings.range(dateText: "Friday, October 16, 2026", timeText: "1:30 PM to 2:00 PM", calendar: calendar))
        XCTAssertEqual(calendar.component(.hour, from: pm.start), 13)
        let midnight = try XCTUnwrap(BrowserCalendarMeetings.range(dateText: "7 November 2026", timeText: "12:00 AM – 1:00 AM", calendar: calendar))
        XCTAssertEqual(calendar.component(.hour, from: midnight.start), 0)
        XCTAssertNil(BrowserCalendarMeetings.range(dateText: "11 November 2026", timeText: "25:00 – 26:00", calendar: calendar))
    }

    func testMeetingLinksMatchTheReference() throws {
        let urls = ["https://meet.google.com/abc-defg-hij", "https://meet.google.com/abc-defg-hij/", "https://meet.google.com/abcdefghij",
                    "https://teams.microsoft.com/l/meetup-join/19%3a", "https://teams.live.com/meet/9381", "https://teams.microsoft.com/meet/12a",
                    "http://meet.google.com/abc-defg-hij", "https://meet.google.com:8443/abc-defg-hij", "https://evil.test/meet/1"]
        for text in urls {
            let url = try XCTUnwrap(URL(string: text))
            XCTAssertEqual(CalendarExtraction.isMeetingURL(url), ReferenceBrowserCalendar.isMeetingURL(url), text)
        }
    }
}
