@testable import Diduny
import XCTest

/// CAL-1 safety net (docs/specs/perf/02-calendar-meetings.md, CAL-1 §3), written against the code before
/// CAL-1 and passing there.
@MainActor final class CalendarRefreshCharacterizationTests: XCTestCase {
    final class Box: @unchecked Sendable {
        var snapshot: ScheduledCalendarSnapshot
        var fails = false
        var reads = 0
        var passes = 0
        init(_ snapshot: ScheduledCalendarSnapshot) { self.snapshot = snapshot }
    }

    private static let calendars: [CalendarChoice] = [
        .init(id: "w", title: "Work", source: "me@work.com", sourceID: "work", sourceKind: .exchange),
        .init(id: "h", title: "Home", source: "iCloud", sourceID: "home", sourceKind: .iCloud)
    ]

    private func meeting(_ id: String, _ calendarID: String, inMinutes minutes: Double) -> CalendarMeeting {
        let start = Date().addingTimeInterval(minutes * 60)
        return CalendarMeeting(id: id, calendarID: calendarID, title: id, start: start, end: start.addingTimeInterval(1800))
    }

    private func makeConnection(_ box: Box) -> CalendarConnection {
        CalendarConnection(defaults: UserDefaults(suiteName: "CalendarRefreshChar-\(UUID())")!, authorize: { true },
                           read: { _ in
                               box.reads += 1
                               if box.fails { throw CocoaError(.fileReadUnknown) }
                               return box.snapshot
                           },
                           syncBlocks: { _ in box.passes += 1; return CalendarBlockResult() })
    }

    /// Copy of `CalendarBlockingTests.settle`.
    private func settle(_ connection: CalendarConnection) async {
        for _ in 0 ..< 40 {
            await Task.yield()
            while connection.busy || connection.blockSyncing { await Task.yield() }
        }
    }

    /// Selects exactly the work calendar.
    private func connectWorkOnly(_ connection: CalendarConnection) async {
        await connection.connect()
        await settle(connection)
        connection.selectCalendar("w", selected: true)
        connection.selectCalendar("h", selected: false)
        await settle(connection)
    }

    func testRefreshAssignsMeetingsOfSelectedCalendarsOnly() async {
        let box = Box(ScheduledCalendarSnapshot(calendars: Self.calendars, meetings: [
            meeting("m1", "w", inMinutes: 60), meeting("m2", "w", inMinutes: 120), meeting("m3", "h", inMinutes: 90)
        ]))
        let connection = makeConnection(box)
        defer { connection.disconnect() }
        await connectWorkOnly(connection)
        await connection.refresh()
        XCTAssertEqual(Set(connection.meetings.map(\.id)), ["m1", "m2"])
        XCTAssertNotNil(connection.fetchedAt)
        XCTAssertNil(connection.error)
    }

    func testRefreshFailureClearsFetchedAtAndKeepsRows() async {
        let box = Box(ScheduledCalendarSnapshot(calendars: Self.calendars, meetings: [meeting("m1", "w", inMinutes: 60)]))
        let connection = makeConnection(box)
        defer { connection.disconnect() }
        await connectWorkOnly(connection)
        let rows = connection.meetings
        XCTAssertFalse(rows.isEmpty)
        box.fails = true
        await connection.refresh()
        XCTAssertNil(connection.fetchedAt)
        XCTAssertEqual(connection.meetings, rows)
        XCTAssertNotNil(connection.error)
    }

    /// CAL-2 §3.1: today's behaviour; CAL-2 makes it 2 (`CalendarConnectionRefreshTests.testRefreshDuringARunningReadRunsOnceMore`).
    func testRefreshDuringARunningReadIsDroppedToday() async {
        final class Gate: @unchecked Sendable {
            var reads = 0
            var holdNext = false
            var held: CheckedContinuation<Void, Never>?
        }
        let gate = Gate()
        let snapshot = ScheduledCalendarSnapshot(calendars: Self.calendars, meetings: [])
        let connection = CalendarConnection(defaults: UserDefaults(suiteName: "CalendarRefreshChar-\(UUID())")!, authorize: { true },
                                            read: { _ in
                                                gate.reads += 1
                                                if gate.holdNext {
                                                    gate.holdNext = false
                                                    await withCheckedContinuation { gate.held = $0 }
                                                }
                                                return snapshot
                                            })
        defer { connection.disconnect() }
        await connection.connect()
        await settle(connection)
        let before = gate.reads
        gate.holdNext = true
        let first = Task { await connection.refresh() }
        while gate.held == nil { await Task.yield() }
        await connection.refresh()
        gate.held?.resume()
        _ = await first.value
        await settle(connection)
        XCTAssertEqual(gate.reads - before, 1)
    }

    // testEveryRefreshRunsOneBlockPassWhenBlockingIsOn: today's behaviour; CAL-1 changes the count to 1
    // and replaces this test (CalendarConnectionRefreshTests).

    func testJoinURLAndCleanedNotesMatchTheReference() {
        let inputs: [String] = [
            "https://zoom.us/j/1234567890?pwd=abc",
            "Join: https://meet.google.com/abc-defg-hij",
            "https://teams.microsoft.com/l/meetup-join/19%3ameeting_x%40thread.v2/0?context=%7b%7d",
            "Room 4 / https://us02web.zoom.us/j/9876543210",
            "<p>Agenda</p><br/>1. Plan<br>2. Review</p>________________________________________________________________________________\nMicrosoft Teams meeting\nJoin on your computer\nhttps://teams.microsoft.com/l/meetup-join/abc",
            "Hello &amp; welcome &lt;team&gt;\n\n\n\n\nNotes &nbsp;here\nJoin Zoom Meeting\nhttps://zoom.us/j/111",
            "Contact <someone@example.com> and see <https://example.com/doc>",
            "https://teams.microsoft.com/l/meetup-join/abc%3Chttps://nam.safelinks.protection.outlook.com/?url=x",
            String(repeating: "Long agenda line with words. ", count: 400) + "\nhttps://meet.google.com/xyz-abcd-efg",
            "",
            "   \n\t ",
            "-::~:~::~:~::~:~::~:~::~:~::~\nhttps://meet.google.com/abc-defg-hij\n<div>Footer</div>",
            "<b>Bold</b> <span style=\"x\">text</span> <unknown>kept</unknown>\n==========\nhidden"
        ]
        for input in inputs {
            XCTAssertEqual(CalendarMeeting.joinURL(in: input), ReferenceCalendarText.joinURL(in: input), input.prefix(60).description)
            XCTAssertEqual(CalendarMeeting.cleanedNotes(input), ReferenceCalendarText.cleanedNotes(input), input.prefix(60).description)
        }
        XCTAssertNil(CalendarMeeting.cleanedNotes(nil))
    }
}

/// Verbatim copies of `CalendarMeeting.cleanedNotes` and `joinURL(in:)` before CAL-1 (commit 7370077b8d),
/// which built the regular expressions and the link detector on every call.
enum ReferenceCalendarText {
    static func cleanedNotes(_ notes: String?) -> String? {
        guard var text = notes else { return nil }
        text = text.replacingOccurrences(of: #"(?i)<br\s*/?>|</p>|</div>|</li>"#, with: "\n", options: .regularExpression)
            .replacingOccurrences(of: #"(?i)</?(?:a|b|blockquote|body|br|code|div|em|font|h[1-6]|head|hr|html|i|img|li|meta|ol|p|pre|small|span|strong|style|sub|sup|table|tbody|td|th|thead|tr|u|ul)(?=[\s/>])[^>]*>"#,
                                  with: "", options: .regularExpression)
        for (entity, value) in [("&nbsp;", " "), ("&lt;", "<"), ("&gt;", ">"), ("&quot;", "\""), ("&#39;", "'"), ("&amp;", "&")] {
            text = text.replacingOccurrences(of: entity, with: value)
        }
        let boilerplate = ["microsoft teams meeting", "join zoom meeting", "join with google meet", "join on your computer",
                           "-::~:~::~", "click here to join the meeting"]
        var kept: [String] = []
        for line in text.components(separatedBy: .newlines) {
            let trimmed = line.trimmingCharacters(in: .whitespaces)
            let lower = trimmed.lowercased()
            if boilerplate.contains(where: { lower.hasPrefix($0) }) || trimmed.range(of: #"^[_\-─━=]{10,}$"#, options: .regularExpression) != nil {
                break
            }
            kept.append(trimmed)
        }
        let joined = kept.joined(separator: "\n").replacingOccurrences(of: #"\n{3,}"#, with: "\n\n", options: .regularExpression)
        return joined.nilIfBlank
    }

    static func joinURL(in text: String) -> URL? {
        guard let detector = try? NSDataDetector(types: NSTextCheckingResult.CheckingType.link.rawValue) else { return nil }
        return detector.matches(in: text, range: NSRange(text.startIndex..., in: text)).compactMap(\.url)
            .compactMap { url -> URL? in
                guard CalendarMeeting.isJoinURL(url) else { return nil }
                let value = url.absoluteString
                let suffix = value.range(
                    of: #"(?i)(?:%3c|&lt;|<)https://(?:[a-z0-9-]+\.)*safelinks\.protection\.outlook\.com(?:[/?#]|$)"#,
                    options: .regularExpression)
                guard let suffix else { return url }
                guard let clean = URL(string: String(value[..<suffix.lowerBound])), CalendarMeeting.isJoinURL(clean) else { return nil }
                return clean
            }.first
    }
}
