import Foundation
@testable import Diduny

/// A verbatim copy of the browser calendar parsing before CAL-4 (regex compiled per call, a new
/// `DateFormatter` per try). The golden tests compare the shipped code against it.
enum ReferenceBrowserCalendar {
    static func event(from label: String, provider: CalendarProvider) -> VisibleEvent? {
        let title: String, time: String, date: String
        switch provider {
        case .google:
            guard let match = groups(#"^(\d{1,2}:\d{2}(?:\s?[AP]M)?\s*[–−-]\s*\d{1,2}:\d{2}(?:\s?[AP]M)?),\s*(.+),\s*(\d{1,2}\s+[^,]+\s+\d{4})$"#, label) else { return nil }
            time = match[0]; date = match[2]
            let metadata = [", Персональне", ", Календар:", ", Personal", ", Calendar:"]
            guard let boundary = metadata.compactMap({ match[1].range(of: $0)?.lowerBound }).min() else { return nil }
            title = String(match[1][..<boundary])
        case .microsoft:
            guard let match = groups(#"^(.+?),\s*(\d{1,2}:\d{2}(?:\s?[AP]M)?\s+to\s+\d{1,2}:\d{2}(?:\s?[AP]M)?),\s*((?:Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday),\s+\w+\s+\d{1,2},\s+\d{4})(?:,|$)"#, label) else { return nil }
            title = match[0]; time = match[1]; date = match[2]
        }
        guard !title.isEmpty else { return nil }
        return VisibleEvent(title: title, displayedTime: time, displayedDate: date,
                            cancelled: ["Canceled:", "Cancelled:", "Скасовано:"].contains(where: title.hasPrefix))
    }

    static func isMeetingURL(_ url: URL) -> Bool {
        guard url.scheme?.lowercased() == "https", url.user == nil, url.password == nil,
              url.port == nil || url.port == 443 else { return false }
        switch url.host?.lowercased() {
        case "meet.google.com": return groups(#"^/([a-z]{3}-[a-z]{4}-[a-z]{3})/?$"#, url.path) != nil
        case "teams.microsoft.com", "teams.live.com":
            return url.path.hasPrefix("/l/meetup-join/") || groups(#"^/meet/([0-9]+)/?$"#, url.path) != nil
        default: return false
        }
    }

    static func groups(_ pattern: String, _ text: String) -> [String]? {
        guard let regex = try? NSRegularExpression(pattern: pattern),
              let match = regex.firstMatch(in: text, range: NSRange(text.startIndex..., in: text)) else { return nil }
        return (1..<match.numberOfRanges).compactMap { Range(match.range(at: $0), in: text).map { String(text[$0]) } }
    }

    static func range(dateText: String, timeText: String, calendar: Calendar = .current) -> (start: Date, end: Date)? {
        guard let day = day(dateText, calendar: calendar), let clock = clock(timeText) else { return nil }
        guard let start = calendar.date(bySettingHour: clock.startHour, minute: clock.startMinute, second: 0, of: day),
              var end = calendar.date(bySettingHour: clock.endHour, minute: clock.endMinute, second: 0, of: day) else { return nil }
        if end <= start { end = calendar.date(byAdding: .day, value: 1, to: end) ?? end }
        return (start, end)
    }

    static func day(_ text: String, calendar: Calendar) -> Date? {
        let formats = ["EEEE, MMMM d, yyyy", "MMMM d, yyyy", "d MMMM yyyy"]
        let locales = [Locale(identifier: "en_US_POSIX"), Locale(identifier: "uk_UA"), calendar.locale ?? .current]
        for format in formats {
            for locale in locales {
                let formatter = DateFormatter()
                formatter.calendar = calendar
                formatter.timeZone = calendar.timeZone
                formatter.locale = locale
                formatter.dateFormat = format
                if let date = formatter.date(from: text) { return calendar.startOfDay(for: date) }
            }
        }
        return nil
    }

    static func clock(_ text: String) -> (startHour: Int, startMinute: Int, endHour: Int, endMinute: Int)? {
        let pattern = #"(\d{1,2}):(\d{2})(?:\s*([AaPp][Mm]))?\s*(?:to|[–−-])\s*(\d{1,2}):(\d{2})(?:\s*([AaPp][Mm]))?"#
        guard let regex = try? NSRegularExpression(pattern: pattern),
              let match = regex.firstMatch(in: text, range: NSRange(text.startIndex..., in: text)),
              let startHour = piece(text, match, 1).flatMap(Int.init),
              let startMinute = piece(text, match, 2).flatMap(Int.init),
              let endHour = piece(text, match, 4).flatMap(Int.init),
              let endMinute = piece(text, match, 5).flatMap(Int.init),
              let start = hour(startHour, piece(text, match, 3)),
              let end = hour(endHour, piece(text, match, 6) ?? piece(text, match, 3)) else { return nil }
        guard (0..<60).contains(startMinute), (0..<60).contains(endMinute) else { return nil }
        return (start, startMinute, end, endMinute)
    }

    static func piece(_ text: String, _ match: NSTextCheckingResult, _ index: Int) -> String? {
        guard match.range(at: index).location != NSNotFound, let range = Range(match.range(at: index), in: text) else { return nil }
        return String(text[range])
    }

    static func hour(_ value: Int, _ ampm: String?) -> Int? {
        guard let ampm else { return (0...23).contains(value) ? value : nil }
        let afternoon = ampm.lowercased().hasPrefix("p")
        guard (1...12).contains(value) else { return nil }
        if value == 12 { return afternoon ? 12 : 0 }
        return afternoon ? value + 12 : value
    }
}
