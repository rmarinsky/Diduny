#if TEST_BUILD
    import Foundation

    /// `--ui-testing-calendar=sample`: three demo accounts with a week of meetings, in place of EventKit.
    /// Nothing reads or writes the Mac's calendars; for screenshots and the release GIF.
    @MainActor
    enum UITestCalendar {
        static var isSample: Bool { UITestHarness.value(of: "--ui-testing-calendar") == "sample" }

        static func connection() -> CalendarConnection {
            let snapshot = sample()
            let connection = CalendarConnection(
                defaults: .standard, authorize: { true },
                read: { _ in snapshot },
                readRange: { _, from, to in snapshot.meetings.filter { $0.end > from && $0.start < to } },
                syncBlocks: { request in
                    var result = CalendarBlockResult()
                    for block in CalendarBlocking.preview(meetings: snapshot.meetings, request: request).blocks {
                        result.blockedIn[block.sourceKey, default: []].insert(block.accountID)
                    }
                    return result
                },
                removeBlocks: { 0 }
            )
            Task { await connection.connect() }
            return connection
        }

        private static func sample() -> ScheduledCalendarSnapshot {
            let accounts = [("work", "Work", "alex@acme.example", 0x3B82F6), ("client", "Client", "alex@northwind.example", 0x10B981),
                            ("home", "Personal", "alex@icloud.example", 0xF59E0B)]
            let calendars = accounts.map { id, title, source, color in
                CalendarChoice(id: id, title: title, source: source, sourceID: id, sourceKind: .exchange, colorRGB: UInt32(color))
            }
            let day = Calendar.current.startOfDay(for: Date())
            func at(_ dayOffset: Int, _ hour: Double) -> Date {
                Calendar.current.date(byAdding: .day, value: dayOffset, to: day)!.addingTimeInterval(hour * 3600)
            }
            let plan: [(String, String, Int, Double, Double)] = [
                ("work", "Sprint planning", 1, 9.5, 10.5), ("client", "Northwind weekly sync", 1, 11, 12),
                ("work", "Design review", 1, 14, 15), ("home", "Dentist", 1, 16.5, 17.25),
                ("client", "Roadmap workshop", 2, 10, 11.5), ("work", "1:1 with Dana", 2, 13, 13.5),
                ("work", "Release check-in", 3, 9, 9.5), ("client", "Demo for Northwind", 3, 15, 16),
                ("home", "School pickup", 4, 15.5, 16), ("work", "Team retro", 4, 11, 12),
            ]
            let meetings = plan.enumerated().map { index, item in
                let (calendarID, title, offset, from, to) = item
                let account = accounts.first { $0.0 == calendarID }!
                return CalendarMeeting(id: "demo-\(index)", calendarID: calendarID, title: title,
                                       start: at(offset, from), end: at(offset, to),
                                       calendarTitle: account.1, calendarColorRGB: UInt32(account.3),
                                       accountID: calendarID, blockKey: "demo-\(index)", free: false)
            }
            return ScheduledCalendarSnapshot(calendars: calendars, meetings: meetings, defaultCalendarID: "work")
        }
    }
#endif
