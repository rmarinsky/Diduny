import AppKit
import SwiftUI

/// The Calendar page: one week of meetings from every shown account, with their recordings.
/// Diduny's own Busy blocks are not listed; a meeting shows small marks for the accounts it blocks.
struct CalendarWeekView: View {
    @State private var connection = CalendarConnection.shared
    @State private var weekStart = CalendarWeekView.startOfWeek(Date())
    @State private var meetings: [CalendarMeeting] = []
    @State private var selected: CalendarMeeting?
    @State private var readFailed = false
    @State private var reloads = 0

    static let hourHeight: CGFloat = 44
    private static let hourColumn: CGFloat = 44

    var body: some View {
        PageScaffold(title: "Calendar", subtitle: LocalizedStringKey(stringLiteral: weekTitle), scrolls: false) {
            HStack(spacing: DS.Space.sm) {
                Button { move(-1) } label: { Image(systemName: "chevron.left") }
                    .accessibilityLabel(Text("Previous week"))
                Button("Today") { weekStart = Self.startOfWeek(Date()) }
                Button { move(1) } label: { Image(systemName: "chevron.right") }
                    .accessibilityLabel(Text("Next week"))
                SettingsPageButton(target: .meetings, meetingsTab: .calendar)
            }
            .buttonStyle(.bordered)
        } content: {
            if connection.configuration.connected {
                VStack(alignment: .leading, spacing: DS.Space.md) {
                    if readFailed {
                        Banner(message: Text("Could not read your calendars")) {
                            Button("Retry") { reloads += 1 }.buttonStyle(.bordered)
                        }
                    }
                    if let conflict { conflictBanner(conflict) }
                    if connection.needsBlockingOffer {
                        Banner(message: Text("Diduny can block time in your other calendars when one of them has a meeting.")) {
                            Button("Turn on…") { CalendarBlockingOffer.shared.present = true }.buttonStyle(.bordered)
                        }
                    }
                    grid
                }
                .padding(.bottom, DS.Space.lg)
            } else {
                EmptyState(icon: "calendar.badge.plus", title: "Connect your calendars",
                           message: "See the meetings of all your accounts in one week, with their recordings.") {
                    Button("Open Calendar settings") { MainWindowController.shared.showMeetings(tab: .calendar) }
                        .buttonStyle(.borderedProminent).tint(DS.Palette.accent)
                }
            }
        }
        // Reloads when the calendar data may differ, not on every read (CAL-1).
        .task(id: "\(weekStart.timeIntervalSince1970)-\(connection.changeRevision)-\(reloads)") {
            await load()
        }
    }

    // MARK: Data

    private var days: [Date] {
        (0..<7).compactMap { Calendar.current.date(byAdding: .day, value: $0, to: weekStart) }
    }

    private var weekTitle: String {
        guard let last = days.last else { return "" }
        let style = Date.FormatStyle().day().month(.abbreviated)
        return weekStart.formatted(style) + " – " + last.formatted(style.year())
    }

    static func startOfWeek(_ date: Date) -> Date {
        Calendar.current.dateInterval(of: .weekOfYear, for: date)?.start ?? Calendar.current.startOfDay(for: date)
    }

    private func move(_ weeks: Int) {
        weekStart = Calendar.current.date(byAdding: .weekOfYear, value: weeks, to: weekStart) ?? weekStart
    }

    private func load() async {
        guard connection.configuration.connected,
              let end = Calendar.current.date(byAdding: .day, value: 7, to: weekStart) else { meetings = []; return }
        let loaded: [CalendarMeeting]
        do {
            loaded = try await connection.readMeetings(from: weekStart, to: end)
        } catch {
            // The week shown stays; an empty week would say there are no meetings.
            if !Task.isCancelled { readFailed = true }
            return
        }
        // The week changed during the read: the new week's load publishes instead.
        guard !Task.isCancelled else { return }
        readFailed = false
        meetings = loaded
            .filter { !$0.cancelled }
            .sorted { $0.start < $1.start }
    }

    private func color(_ meeting: CalendarMeeting) -> Color {
        let account = connection.accounts.first { $0.id == meeting.accountID }
        return Color(rgb: account?.colorRGB ?? meeting.calendarColorRGB ?? 0x808080)
    }

    private func recording(for meeting: CalendarMeeting) -> Recording? {
        RecordingsLibraryStorage.shared.recordings.first { $0.calendarMeeting?.id == meeting.id }
    }

    /// The first future overlap of two busy meetings from different accounts.
    private var conflict: (CalendarMeeting, CalendarMeeting)? {
        let busy = meetings.filter { $0.canRemind && $0.free != true && $0.end > Date() && $0.accountID != nil }
        for (index, first) in busy.enumerated() {
            if let second = busy[(index + 1)...].first(where: {
                $0.accountID != first.accountID && $0.start < first.end && first.start < $0.end && $0.blockKey != first.blockKey
            }) { return (first, second) }
        }
        return nil
    }

    private func conflictBanner(_ pair: (CalendarMeeting, CalendarMeeting)) -> some View {
        let time = pair.1.start.formatted(.dateTime.weekday(.abbreviated).hour().minute())
        let names = [pair.0, pair.1].map { "«\(displayTitle($0))» (\(connection.accountName(id: $0.accountID ?? "")))" }
        return Banner(message: Text("Conflict on \(time): \(names[0]) and \(names[1]).")) {
            Button("Show") { selected = pair.1 }.buttonStyle(.bordered)
        }
    }

    // MARK: Grid

    private var grid: some View {
        VStack(spacing: 0) {
            HStack(spacing: 0) {
                Color.clear.frame(width: Self.hourColumn, height: 0)
                ForEach(days, id: \.self) { day in dayHeader(day).frame(maxWidth: .infinity) }
            }
            .padding(.bottom, DS.Space.xs)
            Rectangle().fill(DS.Palette.line).frame(height: 1)
            ScrollViewReader { proxy in
                ScrollView(.vertical) {
                    HStack(alignment: .top, spacing: 0) {
                        hourLabels
                        ForEach(days, id: \.self) { day in dayColumn(day).frame(maxWidth: .infinity) }
                    }
                    .frame(height: Self.hourHeight * 24)
                }
                // After the first layout; scrolling in onAppear runs before the rows exist.
                .onAppear { DispatchQueue.main.async { proxy.scrollTo(8, anchor: .top) } }
            }
        }
        .background(DS.Palette.card, in: RoundedRectangle(cornerRadius: DS.Radius.card))
        .overlay(RoundedRectangle(cornerRadius: DS.Radius.card).strokeBorder(DS.Palette.cardBorder))
        .clipShape(RoundedRectangle(cornerRadius: DS.Radius.card))
    }

    private func dayHeader(_ day: Date) -> some View {
        let today = Calendar.current.isDateInToday(day)
        let dayStart = Calendar.current.startOfDay(for: day)
        let nextDay = CalendarWeekLayout.nextDay(after: dayStart)
        // A multi-day event shows on every day it covers; its end is exclusive.
        let allDay = meetings.filter { $0.allDay && $0.start < nextDay && $0.end > dayStart }
        return VStack(spacing: 2) {
            Text(verbatim: day.formatted(.dateTime.weekday(.abbreviated)).capitalized)
                .font(DS.Font.caption).foregroundStyle(DS.Palette.secondary)
            Text(verbatim: day.formatted(.dateTime.day()))
                .font(DS.Font.headline.monospacedDigit())
                .foregroundStyle(today ? DS.Palette.accent : DS.Palette.text)
            ForEach(allDay) { meeting in
                Text(verbatim: displayTitle(meeting)).font(DS.Font.caption).lineLimit(1)
                    .padding(.horizontal, DS.Space.xs)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .background(color(meeting).opacity(0.18), in: RoundedRectangle(cornerRadius: 4))
                    .padding(.horizontal, 2)
            }
        }
        .padding(.top, DS.Space.sm)
    }

    private var hourLabels: some View {
        VStack(spacing: 0) {
            ForEach(0..<24, id: \.self) { hour in
                Text(verbatim: String(format: "%02d:00", hour))
                    .font(DS.Font.caption.monospacedDigit()).foregroundStyle(DS.Palette.secondary)
                    .frame(width: Self.hourColumn, height: Self.hourHeight, alignment: .topTrailing)
                    .padding(.trailing, DS.Space.xs)
                    .offset(y: -6)
                    .id(hour)
            }
        }
        .frame(width: Self.hourColumn)
    }

    private func dayColumn(_ day: Date) -> some View {
        let dayStart = Calendar.current.startOfDay(for: day)
        let dayEnd = CalendarWeekLayout.nextDay(after: dayStart)
        let items = meetings.filter { !$0.allDay && $0.end > dayStart && $0.start < dayEnd }
        let lanes = CalendarWeekLayout.lanes(items.map { ($0.start, $0.end) })
        return GeometryReader { geometry in
            ZStack(alignment: .topLeading) {
                VStack(spacing: 0) {
                    ForEach(0..<24, id: \.self) { _ in
                        Rectangle().fill(DS.Palette.separator).frame(height: 1)
                            .frame(maxHeight: .infinity, alignment: .top)
                    }
                }
                Rectangle().fill(DS.Palette.separator).frame(width: 1).frame(maxHeight: .infinity)
                ForEach(Array(items.enumerated()), id: \.element.id) { index, meeting in
                    let lane = lanes[index]
                    let width = (geometry.size.width - 4) / CGFloat(lane.count)
                    let top = CalendarWeekLayout.clockHours(meeting.start, dayStart: dayStart, dayEnd: dayEnd) * Self.hourHeight
                    let bottom = CalendarWeekLayout.clockEndHours(start: meeting.start, end: meeting.end, dayStart: dayStart, dayEnd: dayEnd) * Self.hourHeight
                    eventBlock(meeting)
                        .frame(width: max(8, width - 2), height: max(18, bottom - top - 2))
                        .offset(x: 2 + CGFloat(lane.index) * width, y: top + 1)
                }
                if Calendar.current.isDateInToday(day) {
                    Rectangle().fill(DS.Palette.accent).frame(height: 2)
                        // `menuClock` moves every 15 s, so the line moves without a reload.
                        .offset(y: CalendarWeekLayout.clockHours(connection.menuClock, dayStart: dayStart, dayEnd: dayEnd) * Self.hourHeight)
                }
            }
        }
    }

    private func displayTitle(_ meeting: CalendarMeeting) -> String {
        connection.configuration.hideNames ? String(localized: "Meeting") : meeting.title
    }

    private func eventBlock(_ meeting: CalendarMeeting) -> some View {
        let tint = color(meeting)
        let faded = meeting.declined || meeting.end < connection.menuClock
        let blocked = connection.blockedAccounts(for: meeting)
        return Button { selected = meeting } label: {
            VStack(alignment: .leading, spacing: 1) {
                HStack(spacing: 3) {
                    if recording(for: meeting) != nil {
                        Image(systemName: "waveform").font(.system(size: 9, weight: .semibold))
                            .accessibilityLabel(Text("Recorded"))
                    }
                    Text(verbatim: displayTitle(meeting)).font(.system(size: 11, weight: .semibold)).lineLimit(2)
                }
                Text(verbatim: meeting.start.formatted(date: .omitted, time: .shortened))
                    .font(.system(size: 10)).foregroundStyle(DS.Palette.secondary).lineLimit(1)
                Spacer(minLength: 0)
                if !blocked.isEmpty {
                    HStack(spacing: 2) {
                        ForEach(blocked, id: \.self) { id in
                            let rgb = connection.accounts.first { $0.id == id }?.colorRGB ?? 0x808080
                            RoundedRectangle(cornerRadius: 1).fill(Color(rgb: rgb)).frame(width: 8, height: 3)
                        }
                    }
                    .accessibilityLabel(Text("Busy also in \(blocked.map { connection.accountName(id: $0) }.joined(separator: ", "))"))
                }
            }
            .padding(.horizontal, 5).padding(.vertical, 3)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            .background(tint.opacity(faded ? 0.08 : 0.18), in: RoundedRectangle(cornerRadius: 5))
            .overlay(alignment: .leading) { Rectangle().fill(tint).frame(width: 3) }
            .clipShape(RoundedRectangle(cornerRadius: 5))
            .opacity(faded ? 0.6 : 1)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .popover(isPresented: Binding(get: { selected?.id == meeting.id }, set: { if !$0 { selected = nil } }),
                 arrowEdge: .trailing) {
            CalendarEventInspector(meeting: meeting, connection: connection, recording: recording(for: meeting))
        }
    }
}

/// Side-by-side columns for overlapping events.
enum CalendarWeekLayout {
    /// The next local midnight. A day is 23 or 25 hours long when the clocks change.
    static func nextDay(after dayStart: Date, calendar: Calendar = .current) -> Date {
        calendar.date(byAdding: .day, value: 1, to: dayStart) ?? dayStart.addingTimeInterval(86400)
    }

    /// The local clock time of `date` in hours on the day's grid, clipped to the day: 09:00 is 9 on any day.
    static func clockHours(_ date: Date, dayStart: Date, dayEnd: Date, calendar: Calendar = .current) -> Double {
        if date <= dayStart { return 0 }
        if date >= dayEnd { return 24 }
        let parts = calendar.dateComponents([.hour, .minute, .second], from: date)
        return Double(parts.hour ?? 0) + Double(parts.minute ?? 0) / 60 + Double(parts.second ?? 0) / 3600
    }

    /// The end on the grid. In the repeated hour of a clock change, the clock time can come before the
    /// start (01:45 → 01:15); then the event keeps its real length, so a 30-minute event stays 30 minutes.
    static func clockEndHours(start: Date, end: Date, dayStart: Date, dayEnd: Date, calendar: Calendar = .current) -> Double {
        let startHours = clockHours(start, dayStart: dayStart, dayEnd: dayEnd, calendar: calendar)
        let clipped = min(end, dayEnd).timeIntervalSince(max(start, dayStart)) / 3600
        return min(24, max(clockHours(end, dayStart: dayStart, dayEnd: dayEnd, calendar: calendar), startHours + clipped))
    }

    static func lanes(_ items: [(start: Date, end: Date)]) -> [(index: Int, count: Int)] {
        var result = Array(repeating: (index: 0, count: 1), count: items.count)
        let order = items.indices.sorted { items[$0].start < items[$1].start }
        var group: [Int] = []
        var laneEnds: [Date] = []
        var groupEnd = Date.distantPast
        func close() {
            for member in group { result[member].count = laneEnds.count }
            group = []; laneEnds = []
        }
        for index in order {
            let item = items[index]
            if item.start >= groupEnd { close(); groupEnd = item.end }
            groupEnd = max(groupEnd, item.end)
            if let free = laneEnds.firstIndex(where: { $0 <= item.start }) {
                laneEnds[free] = item.end; result[index].index = free
            } else {
                laneEnds.append(item.end); result[index].index = laneEnds.count - 1
            }
            group.append(index)
        }
        close()
        return result
    }
}

/// The popover of one meeting: where its time is blocked, its recording and the calendar.
struct CalendarEventInspector: View {
    let meeting: CalendarMeeting
    let connection: CalendarConnection
    let recording: Recording?

    var body: some View {
        VStack(alignment: .leading, spacing: DS.Space.md) {
            VStack(alignment: .leading, spacing: DS.Space.xs) {
                Text(verbatim: connection.configuration.hideNames ? String(localized: "Meeting") : meeting.title)
                    .font(DS.Font.groupHeading)
                Text(verbatim: meeting.scheduleLine).font(DS.Font.callout).foregroundStyle(DS.Palette.secondary)
                if let account = meeting.accountID {
                    Text(verbatim: connection.accountName(id: account)).font(DS.Font.callout).foregroundStyle(DS.Palette.secondary)
                }
            }
            if connection.canBlock(meeting) {
                Divider()
                let blocked = connection.blockedAccounts(for: meeting)
                Text(verbatim: blocked.isEmpty
                     ? String(localized: "Not blocked in other calendars.")
                     : String(localized: "Busy also in: \(blocked.map { connection.accountName(id: $0) }.joined(separator: ", "))"))
                    .font(DS.Font.callout)
                Toggle("Block my other calendars", isOn: Binding(get: { connection.isBlocked(meeting) },
                                                                 set: { connection.setBlocked(meeting, $0) }))
                    .toggleStyle(.switch).controlSize(.small)
            }
            Divider()
            HStack {
                if let recording {
                    Button("Open recording") { MainWindowController.shared.showRecording(id: recording.id) }
                }
                if let link = meeting.calendarAppURL {
                    Button("Open in Calendar") { NSWorkspace.shared.open(link) }
                }
            }
            .buttonStyle(.bordered)
        }
        .padding(DS.Space.lg)
        .frame(width: 300, alignment: .leading)
    }
}

/// The one-time question for people who connected calendars before Busy blocks existed.
@Observable @MainActor final class CalendarBlockingOffer {
    static let shared = CalendarBlockingOffer()
    var present = false
}

struct CalendarBlockingOfferSheet: View {
    let connection: CalendarConnection
    let close: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: DS.Space.lg) {
            Label("Block time in your other calendars?", systemImage: "calendar.badge.clock").font(.title2.bold())
            Text("When one account has a meeting, Diduny adds a \"Busy\" event at that time to the main calendar of your other accounts. People who book time with you see that you are busy and nothing else.")
            Text("Busy events carry only the title \"Busy\" and, if you choose, a short note. They have no guests or meeting details, so nobody gets an invitation. They move and disappear with their meetings. Turning this off removes them.")
                .foregroundStyle(DS.Palette.secondary)
            HStack {
                Button("Not now") { connection.answerBlockingOffer(enable: false); close() }
                    .keyboardShortcut(.cancelAction)
                Spacer()
                Button("Turn on") { connection.answerBlockingOffer(enable: true); close() }
                    .keyboardShortcut(.defaultAction)
            }
        }
        .padding(28).frame(width: 520)
    }
}
