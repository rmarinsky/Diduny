import Foundation

/// One calendar account of macOS (Google, Exchange, iCloud…). Blocks go into its main calendar.
struct CalendarAccount: Identifiable, Equatable, Sendable {
    let id: String
    /// The account's own name in macOS, often the email address.
    let sourceTitle: String
    let kind: CalendarSourceKind
    let calendars: [CalendarChoice]
    /// Where blocks go. Nil when the account has no calendar Diduny can write to.
    let mainCalendarID: String?

    /// Local and subscription calendars are seen by nobody else, so blocks there have no use.
    var canBlock: Bool { mainCalendarID != nil && [.exchange, .calDAV, .iCloud].contains(kind) }
    var mainCalendar: CalendarChoice? { calendars.first { $0.id == mainCalendarID } }
    var writableCalendars: [CalendarChoice] { calendars.filter { !$0.readOnly && !$0.subscription && !$0.birthday } }
    var colorRGB: UInt32 { mainCalendar?.colorRGB ?? calendars.first?.colorRGB ?? 0x808080 }

    /// Accounts in the order macOS lists their calendars. The main calendar is the user's pick, else
    /// the Mac's calendar for new events, else the writable calendar named like the account (Google's
    /// primary calendar carries the email), else the first writable one.
    static func accounts(from calendars: [CalendarChoice], defaultCalendarID: String?,
                         picks: [String: String]) -> [CalendarAccount] {
        var order: [String] = []
        var grouped: [String: [CalendarChoice]] = [:]
        for calendar in calendars {
            let id = calendar.sourceID.isEmpty ? calendar.source : calendar.sourceID
            if grouped[id] == nil { order.append(id) }
            grouped[id, default: []].append(calendar)
        }
        return order.compactMap { id in
            guard let calendars = grouped[id], let first = calendars.first else { return nil }
            let writable = calendars.filter { !$0.readOnly && !$0.subscription && !$0.birthday }
            let main = writable.first { $0.id == picks[id] }?.id
                ?? writable.first { $0.id == defaultCalendarID }?.id
                ?? writable.first { $0.title.caseInsensitiveCompare(first.source) == .orderedSame }?.id
                ?? writable.first(where: \.suggested)?.id
            return CalendarAccount(id: id, sourceTitle: first.source, kind: first.sourceKind,
                                   calendars: calendars, mainCalendarID: main)
        }
    }
}

/// The plan for "Busy" blocks: a meeting in one account makes its time busy in the other accounts.
enum CalendarBlocking {
    static let weekChoices = [1, 2, 4, 8]
    static let title = "Busy"
    static var note: String { String(localized: "Busy with another event. This block was created by Diduny.") }

    /// A busy event that other accounts get a block for.
    struct Source: Equatable, Sendable {
        /// Stable across Macs: the event's server ID and the occurrence start.
        let key: String
        let accountID: String
        let start: Date
        let end: Date
    }

    /// A block Diduny made earlier, found in a calendar.
    struct Placed: Equatable, Sendable {
        let eventID: String
        let sourceKey: String
        let accountID: String
        let calendarID: String
        let start: Date
        let end: Date
    }

    /// Time an account is already busy with its own event, so no block is needed there.
    struct Busy: Equatable, Sendable {
        let accountID: String
        let start: Date
        let end: Date
    }

    struct Target: Equatable, Sendable {
        let accountID: String
        let calendarID: String
    }

    enum Change: Equatable, Sendable {
        case create(sourceKey: String, accountID: String, calendarID: String, start: Date, end: Date)
        case move(eventID: String, start: Date, end: Date)
        case delete(eventID: String)
    }

    /// What to create, move and delete so each source has exactly one block in every allowed target account.
    static func plan(sources: [Source], placed: [Placed], busy: [Busy], targets: [Target],
                     excluded: Set<String>, allowedTargets: [String: Set<String>] = [:]) -> [Change] {
        var wanted: [String: (Source, Target)] = [:]
        for source in sources where !excluded.contains(source.key) {
            let allowed = allowedTargets[source.accountID]
            for target in targets where target.accountID != source.accountID {
                if let allowed, !allowed.contains(target.accountID) { continue }
                let covered = busy.contains { $0.accountID == target.accountID && $0.start <= source.start && $0.end >= source.end }
                if !covered { wanted[source.key + "|" + target.accountID] = (source, target) }
            }
        }
        var changes: [Change] = []
        var kept = Set<String>()
        // A stable order, so two Macs keep the same duplicate.
        for block in placed.sorted(by: { ($0.start, $0.eventID) < ($1.start, $1.eventID) }) {
            let key = block.sourceKey + "|" + block.accountID
            guard let (source, target) = wanted[key], target.calendarID == block.calendarID, !kept.contains(key) else {
                changes.append(.delete(eventID: block.eventID)); continue
            }
            kept.insert(key)
            if block.start != source.start || block.end != source.end {
                changes.append(.move(eventID: block.eventID, start: source.start, end: source.end))
            }
        }
        for (key, (source, target)) in wanted.sorted(by: { $0.key < $1.key }) where !kept.contains(key) {
            changes.append(.create(sourceKey: source.key, accountID: target.accountID, calendarID: target.calendarID,
                                   start: source.start, end: source.end))
        }
        return changes
    }

    /// The blocks a request would place for these meetings, before anything is written.
    struct Preview: Equatable, Sendable {
        struct Block: Equatable, Sendable, Identifiable {
            let sourceKey: String
            let accountID: String
            let start: Date
            let end: Date
            let allDay: Bool
            var id: String { sourceKey + "|" + accountID }
        }

        var blocks: [Block] = []
        /// IDs of the meetings that get blocks in other accounts.
        var blocking: Set<String> = []

        /// The first day with blocks from two meetings or more, else the first day with any block.
        func exampleDay(calendar: Calendar = .current) -> Date? {
            let days = Dictionary(grouping: blocks) { calendar.startOfDay(for: $0.start) }
                .mapValues { Set($0.map(\.sourceKey)).count }
            return days.filter { $0.value > 1 }.keys.min() ?? days.keys.min()
        }
    }

    /// The same rules as the calendar pass, on meetings already read.
    static func preview(meetings: [CalendarMeeting], request: CalendarBlockRequest) -> Preview {
        var sources: [Source] = []
        var busy: [Busy] = []
        var bySource: [String: CalendarMeeting] = [:]
        for meeting in meetings {
            guard let account = meeting.accountID, meeting.start < request.to, meeting.end > meeting.start,
                  request.counts(allDay: meeting.allDay, free: meeting.free ?? false,
                                 canceled: meeting.cancelled, declined: meeting.declined)
            else { continue }
            busy.append(.init(accountID: account, start: meeting.start, end: meeting.end))
            if let key = meeting.blockKey, request.sourceCalendars.contains(meeting.calendarID) {
                sources.append(.init(key: key, accountID: account, start: meeting.start, end: meeting.end))
                bySource[key + "|" + account] = meeting
            }
        }
        var preview = Preview()
        for case let .create(key, accountID, _, start, end) in plan(sources: sources, placed: [], busy: busy,
                                                                    targets: request.targets, excluded: request.excluded,
                                                                    allowedTargets: request.allowedTargets) {
            let from = bySource.filter { $0.key.hasPrefix(key + "|") }.map(\.value)
            preview.blocks.append(.init(sourceKey: key, accountID: accountID, start: start, end: end,
                                        allDay: from.contains(where: \.allDay)))
            preview.blocking.formUnion(from.filter { $0.accountID != accountID }.map(\.id))
        }
        return preview
    }

    static let noteLimit = 200

    /// A block's notes: what people read, then the marker for providers that drop the URL.
    static func notes(text: String, url: URL?) -> String {
        text + "\n\n" + (url?.absoluteString ?? "")
    }

    /// The readable part of a block's notes, without the marker and with single spaces,
    /// so a provider that rewraps the notes does not look like a change.
    static func noteText(in notes: String?) -> String {
        (notes ?? "").split(whereSeparator: \.isWhitespace).filter { !$0.hasPrefix("diduny://block") }.joined(separator: " ")
    }

    /// The marker Diduny puts in a block's URL and notes. Blocks are never sources.
    static func markerURL(sourceKey: String) -> URL? {
        var components = URLComponents()
        components.scheme = "diduny"
        components.host = "block"
        components.queryItems = [URLQueryItem(name: "source", value: sourceKey)]
        return components.url
    }

    /// The source key when an event is a Diduny block. The marker alone is not enough, since anyone can
    /// paste it into an invitation: a block is also titled Busy, has no guests or organizer, and sits in
    /// a calendar Diduny can write to.
    static func blockSourceKey(title: String?, hasGuests: Bool, writable: Bool, url: URL?, notes: String?) -> String? {
        guard title == Self.title, !hasGuests, writable else { return nil }
        return sourceKey(url: url, notes: notes)
    }

    /// The source key of a Diduny block, read from its URL or, if a provider dropped the URL, its notes.
    static func sourceKey(url: URL?, notes: String?) -> String? {
        let candidates = [url?.absoluteString] + (notes ?? "").split(whereSeparator: \.isWhitespace).map(String.init)
        for case let text? in candidates where text.hasPrefix("diduny://block") {
            guard let components = URLComponents(string: text), components.scheme == "diduny",
                  components.host == "block", components.path.isEmpty else { continue }
            if let value = components.queryItems?.first(where: { $0.name == "source" })?.value?.nilIfBlank {
                return value
            }
        }
        return nil
    }
}

/// What the blocker asks the calendar store to do in one pass.
struct CalendarBlockRequest: Sendable {
    /// Calendars whose events become sources: the main calendars of the accounts shown in Diduny.
    let sourceCalendars: Set<String>
    let targets: [CalendarBlocking.Target]
    /// Source account ID → target account IDs its meetings may block into. Absent means all targets; empty blocks none.
    var allowedTargets: [String: Set<String>] = [:]
    let excluded: Set<String>
    let from: Date
    let to: Date
    var note = true
    var noteText = CalendarBlocking.note
    /// The person changed the note on this Mac: blocks already placed get the new text. Off otherwise,
    /// so two Macs with different notes do not rewrite each other's blocks every minute.
    var rewriteNotes = false
    var skipFree = true
    var skipAllDay = true
    var skipDeclined = true

    /// Blocks are looked for this far ahead, so a shorter horizon also removes the blocks beyond it.
    var placedTo: Date {
        max(to, from.addingTimeInterval(TimeInterval((CalendarBlocking.weekChoices.max() ?? 8) * 7 * 86400)))
    }

    /// Events that make an account busy and become blocks in the others.
    func counts(allDay: Bool, free: Bool, canceled: Bool, declined: Bool) -> Bool {
        !canceled && !(skipAllDay && allDay) && !(skipFree && free) && !(skipDeclined && declined)
    }
}

struct CalendarBlockResult: Equatable, Sendable {
    /// Source key → accounts that hold its block now.
    var blockedIn: [String: Set<String>] = [:]
    var failures = 0
    var count: Int { blockedIn.values.reduce(0) { $0 + $1.count } }
}
