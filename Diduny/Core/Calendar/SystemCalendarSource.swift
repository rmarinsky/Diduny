import AppKit
import CryptoKit
import EventKit
import Foundation

/// EventKit objects never leave this actor. Only value snapshots reach the UI.
actor SystemCalendarSource {
    private let store = EKEventStore()

    enum Failure: LocalizedError {
        case accessDenied
        var errorDescription: String? { "Calendar access is unavailable. Allow Diduny in System Settings → Privacy & Security → Calendars." }
    }

    func authorize() async throws -> Bool {
        if EKEventStore.authorizationStatus(for: .event) == .fullAccess { return true }
        return try await store.requestFullAccessToEvents()
    }

    func read(selected: Set<String>?) throws -> ScheduledCalendarSnapshot {
        guard EKEventStore.authorizationStatus(for: .event) == .fullAccess else { throw Failure.accessDenied }
        let calendars = store.calendars(for: .event)
        let choices = calendars.map { calendar in
            let kind: CalendarSourceKind
            switch calendar.source.sourceType {
            case .local: kind = .local
            case .exchange: kind = .exchange
            case .calDAV: kind = .calDAV
            case .mobileMe: kind = .iCloud
            case .subscribed: kind = .subscribed
            case .birthdays: kind = .birthdays
            @unknown default: kind = .unknown
            }
            let rgb = calendar.color.map(Self.rgb)
            return CalendarChoice(id: calendar.calendarIdentifier, title: calendar.title, source: calendar.source.title,
                                  sourceID: calendar.source.sourceIdentifier,
                                  eligibleForSuggestion: calendar.type != .birthday && !calendar.isSubscribed && calendar.allowsContentModifications,
                                  sourceKind: kind, colorRGB: rgb, readOnly: !calendar.allowsContentModifications,
                                  subscription: calendar.isSubscribed, birthday: calendar.type == .birthday)
        }
        let included = selected ?? Set(choices.filter(\.suggested).map(\.id))
        let now = Date()
        let meetings = events(in: calendars.filter { included.contains($0.calendarIdentifier) },
                              from: now.addingTimeInterval(-86400), to: now.addingTimeInterval(7 * 86400))
        return ScheduledCalendarSnapshot(calendars: choices, meetings: meetings,
                                         defaultCalendarID: store.defaultCalendarForNewEvents?.calendarIdentifier)
    }

    /// Meetings in the selected calendars for an arbitrary range, used to link past recordings.
    /// EventKit limits one query to four years, so longer ranges are read in yearly chunks.
    func readMeetings(selected: Set<String>, from: Date, to: Date) throws -> [CalendarMeeting] {
        guard EKEventStore.authorizationStatus(for: .event) == .fullAccess else { throw Failure.accessDenied }
        let calendars = store.calendars(for: .event).filter { selected.contains($0.calendarIdentifier) }
        var meetings: [CalendarMeeting] = []
        var chunkStart = from
        while chunkStart < to {
            let chunkEnd = min(to, chunkStart.addingTimeInterval(365 * 86400))
            meetings += events(in: calendars, from: chunkStart, to: chunkEnd)
            chunkStart = chunkEnd
        }
        var seen = Set<String>()
        return meetings.filter { seen.insert($0.id).inserted }
    }

    private func events(in calendars: [EKCalendar], from: Date, to: Date) -> [CalendarMeeting] {
        guard !calendars.isEmpty else { return [] }
        let predicate = store.predicateForEvents(withStart: from, end: to, calendars: calendars)
        return store.events(matching: predicate).compactMap { event -> CalendarMeeting? in
            guard let calendar = event.calendar, let start = event.startDate, let end = event.endDate,
                  !event.calendarItemIdentifier.isEmpty, !Self.isBlock(event) else { return nil }
            let occurrence = (event.hasRecurrenceRules || event.isDetached)
                ? String((event.occurrenceDate ?? start).timeIntervalSince1970) : "single"
            let id = calendar.calendarIdentifier + "/" + event.calendarItemIdentifier + "/" + occurrence
            let url = [event.url?.absoluteString, event.location, event.notes].compactMap { $0 }
                .compactMap { CalendarMeeting.joinURL(in: $0) }.first
            var attendees = (event.attendees ?? []).map { Self.attendee($0, organizer: false) }
            if let organizer = event.organizer {
                let entry = Self.attendee(organizer, organizer: true)
                if let index = attendees.firstIndex(where: { $0.email != nil && $0.email == entry.email }) {
                    attendees[index].isOrganizer = true
                } else {
                    attendees.insert(entry, at: 0)
                }
            }
            let me = attendees.first(where: \.isCurrentUser)
            return CalendarMeeting(id: id, calendarID: calendar.calendarIdentifier,
                                   title: event.title ?? "Untitled event", start: start, end: end, meetingURL: url,
                                   cancelled: event.status == .canceled,
                                   declined: me?.response == .declined,
                                   allDay: event.isAllDay,
                                   notes: CalendarMeeting.cleanedNotes(event.notes),
                                   location: event.location?.nilIfBlank,
                                   attendees: attendees.isEmpty ? nil : attendees,
                                   calendarTitle: calendar.title,
                                   calendarColorRGB: calendar.color.map(Self.rgb),
                                   eventIdentifier: event.eventIdentifier,
                                   lastModified: event.lastModifiedDate,
                                   myResponse: me?.response,
                                   accountID: calendar.source.sourceIdentifier,
                                   blockKey: Self.blockKey(event, start: start),
                                   free: event.availability == .free)
        }
    }

    // MARK: - Busy blocks

    /// The marker alone is not enough: anyone can paste it into an invitation. A block is also titled
    /// Busy, has no guests or organizer, and sits in a calendar Diduny can write to.
    private static func blockSourceKey(_ event: EKEvent) -> String? {
        CalendarBlocking.blockSourceKey(title: event.title, hasGuests: event.hasAttendees || event.organizer != nil,
                                        writable: event.calendar?.allowsContentModifications == true,
                                        url: event.url, notes: event.notes)
    }

    private static func isBlock(_ event: EKEvent) -> Bool { blockSourceKey(event) != nil }

    /// The same occurrence has the same key on every Mac and in every account it was sent to.
    /// Hashed, so a block shows nothing of the event's server ID to people who see its notes.
    private static func blockKey(_ event: EKEvent, start: Date) -> String {
        let id = event.calendarItemExternalIdentifier?.nilIfBlank ?? event.calendarItemIdentifier
        let raw = id + "@" + String(Int((event.occurrenceDate ?? start).timeIntervalSince1970))
        return SHA256.hash(data: Data(raw.utf8)).prefix(16).map { String(format: "%02x", $0) }.joined()
    }

    /// Reads sources and earlier blocks, then creates, moves and deletes blocks to match.
    func syncBlocks(_ request: CalendarBlockRequest) throws -> CalendarBlockResult {
        guard EKEventStore.authorizationStatus(for: .event) == .fullAccess else { throw Failure.accessDenied }
        let calendars = store.calendars(for: .event).filter { !$0.isSubscribed && $0.type != .birthday }
        guard !calendars.isEmpty else { return CalendarBlockResult() }
        let events = store.events(matching: store.predicateForEvents(withStart: request.from, end: request.placedTo, calendars: calendars))
        let notes = { (url: URL?) in request.note ? CalendarBlocking.notes(text: request.noteText, url: url) : nil }
        var noteChanges = 0
        var noteFailures = 0
        var sources: [CalendarBlocking.Source] = []
        var placed: [CalendarBlocking.Placed] = []
        var busy: [CalendarBlocking.Busy] = []
        for event in events {
            guard let calendar = event.calendar, let start = event.startDate, let end = event.endDate else { continue }
            let account = calendar.source.sourceIdentifier
            if let key = Self.blockSourceKey(event) {
                if let id = event.eventIdentifier {
                    placed.append(.init(eventID: id, sourceKey: key, accountID: account,
                                        calendarID: calendar.calendarIdentifier, start: start, end: end))
                    // "What other people see" changed: blocks already placed follow it. The URL keeps the marker.
                    let wanted = notes(event.url ?? CalendarBlocking.markerURL(sourceKey: key))
                    let differs = request.rewriteNotes
                        ? CalendarBlocking.noteText(in: event.notes) != CalendarBlocking.noteText(in: wanted)
                        : (event.notes ?? "").isEmpty != (wanted ?? "").isEmpty
                    if differs {
                        event.notes = wanted
                        if event.url == nil { event.url = CalendarBlocking.markerURL(sourceKey: key) }
                        if (try? store.save(event, span: .thisEvent, commit: false)) != nil { noteChanges += 1 } else { noteFailures += 1 }
                    }
                }
                continue
            }
            let me = event.attendees?.first(where: \.isCurrentUser)
            guard start < request.to, end > start,
                  request.counts(allDay: event.isAllDay, free: event.availability == .free,
                                 canceled: event.status == .canceled, declined: me?.participantStatus == .declined)
            else { continue }
            busy.append(.init(accountID: account, start: start, end: end))
            if request.sourceCalendars.contains(calendar.calendarIdentifier) {
                sources.append(.init(key: Self.blockKey(event, start: start), accountID: account, start: start, end: end))
            }
        }
        let changes = CalendarBlocking.plan(sources: sources, placed: placed, busy: busy,
                                            targets: request.targets, excluded: request.excluded,
                                            allowedTargets: request.allowedTargets)
        var result = CalendarBlockResult()
        result.failures = noteFailures
        var removed = Set<String>()
        for change in changes {
            do {
                switch change {
                case let .create(sourceKey, accountID, calendarID, start, end):
                    guard let calendar = store.calendar(withIdentifier: calendarID) else { result.failures += 1; continue }
                    let block = EKEvent(eventStore: store)
                    block.calendar = calendar
                    block.title = CalendarBlocking.title
                    block.startDate = start
                    block.endDate = end
                    block.availability = .busy
                    block.url = CalendarBlocking.markerURL(sourceKey: sourceKey)
                    block.notes = notes(block.url)
                    try store.save(block, span: .thisEvent, commit: false)
                    result.blockedIn[sourceKey, default: []].insert(accountID)
                case let .move(eventID, start, end):
                    guard let block = store.event(withIdentifier: eventID) else { result.failures += 1; continue }
                    block.startDate = start
                    block.endDate = end
                    try store.save(block, span: .thisEvent, commit: false)
                case let .delete(eventID):
                    // Counted as removed only once it is gone, so a refused delete still shows as placed.
                    if let block = store.event(withIdentifier: eventID) {
                        try store.remove(block, span: .thisEvent, commit: false)
                    }
                    removed.insert(eventID)
                }
            } catch {
                result.failures += 1
                Log.app.error("[CalendarBlocks] change failed: \((error as NSError).domain, privacy: .public) \((error as NSError).code, privacy: .public)")
            }
        }
        for block in placed where !removed.contains(block.eventID) {
            result.blockedIn[block.sourceKey, default: []].insert(block.accountID)
        }
        if !changes.isEmpty || noteChanges > 0 {
            try store.commit()
            Log.app.info("[CalendarBlocks] applied \(changes.count, privacy: .public) changes, \(result.count, privacy: .public) blocks")
        }
        return result
    }

    /// Deletes every Diduny block from a year ago to a year ahead.
    func removeAllBlocks() throws -> Int {
        guard EKEventStore.authorizationStatus(for: .event) == .fullAccess else { throw Failure.accessDenied }
        let calendars = store.calendars(for: .event).filter(\.allowsContentModifications)
        let now = Date()
        var removed = 0
        var start = now.addingTimeInterval(-365 * 86400)
        while start < now.addingTimeInterval(365 * 86400) {
            let end = start.addingTimeInterval(180 * 86400)
            for event in store.events(matching: store.predicateForEvents(withStart: start, end: end, calendars: calendars))
                where Self.isBlock(event) {
                try store.remove(event, span: .thisEvent, commit: false)
                removed += 1
            }
            start = end
        }
        if removed > 0 { try store.commit() }
        return removed
    }

    private static func attendee(_ participant: EKParticipant, organizer: Bool) -> CalendarAttendee {
        let address = participant.url.absoluteString
        let email = address.lowercased().hasPrefix("mailto:") ? String(address.dropFirst(7)).removingPercentEncoding : nil
        let response: CalendarAttendee.Response = switch participant.participantStatus {
        case .accepted, .delegated, .completed: .accepted
        case .declined: .declined
        case .tentative: .tentative
        case .pending, .inProcess: .pending
        default: .unknown
        }
        return CalendarAttendee(name: participant.name?.nilIfBlank, email: email?.nilIfBlank, response: response,
                                isOrganizer: organizer, isCurrentUser: participant.isCurrentUser)
    }

    private static func rgb(_ color: NSColor) -> UInt32 {
        guard let color = color.usingColorSpace(.deviceRGB) else { return 0x808080 }
        return (UInt32(max(0, min(255, color.redComponent * 255))) << 16) |
            (UInt32(max(0, min(255, color.greenComponent * 255))) << 8) |
            UInt32(max(0, min(255, color.blueComponent * 255)))
    }
}

extension CalendarConnection {
    static let shared: CalendarConnection = {
        #if TEST_BUILD
            if UITestCalendar.isSample { return UITestCalendar.connection() }
        #endif
        let source = SystemCalendarSource()
        let connection = CalendarConnection(defaults: .standard, authorize: { try await source.authorize() },
                                            read: { try await source.read(selected: $0) },
                                            readRange: { try await source.readMeetings(selected: $0, from: $1, to: $2) },
                                            syncBlocks: { try await source.syncBlocks($0) },
                                            removeBlocks: { try await source.removeAllBlocks() })
        connection.browserMeetings = { from, to in BrowserCalendarConnection.shared.meetings(from: from, to: to) }
        return connection
    }()
}
