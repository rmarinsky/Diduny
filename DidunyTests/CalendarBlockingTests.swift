@testable import Diduny
import XCTest

@MainActor final class CalendarBlockingTests: XCTestCase {
    private let t0 = Date(timeIntervalSince1970: 1_800_000_000)
    private var work: CalendarBlocking.Target { .init(accountID: "work", calendarID: "work-main") }
    private var client: CalendarBlocking.Target { .init(accountID: "client", calendarID: "client-main") }
    private var home: CalendarBlocking.Target { .init(accountID: "home", calendarID: "home-main") }

    private func source(_ key: String, _ account: String, from: Double = 0, to: Double = 3600) -> CalendarBlocking.Source {
        .init(key: key, accountID: account, start: t0.addingTimeInterval(from), end: t0.addingTimeInterval(to))
    }

    private func placed(_ id: String, _ key: String, _ target: CalendarBlocking.Target,
                        from: Double = 0, to: Double = 3600) -> CalendarBlocking.Placed {
        .init(eventID: id, sourceKey: key, accountID: target.accountID, calendarID: target.calendarID,
              start: t0.addingTimeInterval(from), end: t0.addingTimeInterval(to))
    }

    func testRepeatedClockHourKeepsTheEventLength() {
        var newYork = Calendar(identifier: .gregorian)
        newYork.timeZone = TimeZone(identifier: "America/New_York")!
        let dayStart = newYork.date(from: DateComponents(year: 2026, month: 11, day: 1))!
        let dayEnd = CalendarWeekLayout.nextDay(after: dayStart, calendar: newYork)
        let start = ISO8601DateFormatter().date(from: "2026-11-01T05:45:00Z")! // 01:45 EDT
        let end = ISO8601DateFormatter().date(from: "2026-11-01T06:15:00Z")! // 01:15 EST
        let top = CalendarWeekLayout.clockHours(start, dayStart: dayStart, dayEnd: dayEnd, calendar: newYork)
        let bottom = CalendarWeekLayout.clockEndHours(start: start, end: end, dayStart: dayStart, dayEnd: dayEnd, calendar: newYork)
        XCTAssertEqual(top, 1.75, accuracy: 0.001)
        XCTAssertEqual(bottom - top, 0.5, accuracy: 0.001)
    }

    func testMeetingBlocksEveryOtherAccountButNotItsOwn() {
        let changes = CalendarBlocking.plan(sources: [source("m1", "work")], placed: [], busy: [],
                                            targets: [work, client, home], excluded: [])
        XCTAssertEqual(changes, [
            .create(sourceKey: "m1", accountID: "client", calendarID: "client-main", start: t0, end: t0.addingTimeInterval(3600)),
            .create(sourceKey: "m1", accountID: "home", calendarID: "home-main", start: t0, end: t0.addingTimeInterval(3600))
        ])
    }

    func testTwoCopiesOfOneInvitationInAnAccountGetOneBlockAndTheExtraBlockIsRemoved() {
        // macOS can keep an invitation twice in one calendar (the server copy and one found in Mail).
        let changes = CalendarBlocking.plan(sources: [source("mail-copy", "work"), source("invite", "work")],
                                            placed: [placed("b1", "invite", client), placed("b2", "mail-copy", client)],
                                            busy: [], targets: [work, client], excluded: [])
        XCTAssertEqual(changes, [.delete(eventID: "b2")])
    }

    func testPlacedBlocksThatMatchAreLeftAloneSoPassesSettle() {
        let changes = CalendarBlocking.plan(sources: [source("m1", "work")],
                                            placed: [placed("b1", "m1", client), placed("b2", "m1", home)],
                                            busy: [], targets: [work, client, home], excluded: [])
        XCTAssertEqual(changes, [])
    }

    func testMovedMeetingMovesItsBlocks() {
        let changes = CalendarBlocking.plan(sources: [source("m1", "work", from: 1800, to: 5400)],
                                            placed: [placed("b1", "m1", client)], busy: [],
                                            targets: [work, client], excluded: [])
        XCTAssertEqual(changes, [.move(eventID: "b1", start: t0.addingTimeInterval(1800), end: t0.addingTimeInterval(5400))])
    }

    func testDeletedMeetingDeletesItsBlocks() {
        let changes = CalendarBlocking.plan(sources: [], placed: [placed("b1", "gone", client)], busy: [],
                                            targets: [work, client], excluded: [])
        XCTAssertEqual(changes, [.delete(eventID: "b1")])
    }

    func testAccountWithBlockingOffLosesItsBlocks() {
        let changes = CalendarBlocking.plan(sources: [source("m1", "work")], placed: [placed("b1", "m1", client)],
                                            busy: [], targets: [work], excluded: [])
        XCTAssertEqual(changes, [.delete(eventID: "b1")])
    }

    func testExcludedEventGetsNoBlocks() {
        let changes = CalendarBlocking.plan(sources: [source("m1", "work")], placed: [placed("b1", "m1", client)],
                                            busy: [], targets: [work, client], excluded: ["m1"])
        XCTAssertEqual(changes, [.delete(eventID: "b1")])
    }

    func testTimeAlreadyBusyInTheTargetAccountGetsNoBlock() {
        // The same invitation sent to two addresses: each account is already busy.
        let busy = [CalendarBlocking.Busy(accountID: "client", start: t0.addingTimeInterval(-600), end: t0.addingTimeInterval(3600))]
        let changes = CalendarBlocking.plan(sources: [source("m1", "work")], placed: [], busy: busy,
                                            targets: [work, client], excluded: [])
        XCTAssertEqual(changes, [])
    }

    func testDuplicateBlocksFromTwoMacsKeepOne() {
        let changes = CalendarBlocking.plan(sources: [source("m1", "work")],
                                            placed: [placed("b2", "m1", client), placed("b1", "m1", client)],
                                            busy: [], targets: [work, client], excluded: [])
        XCTAssertEqual(changes, [.delete(eventID: "b2")])
    }

    func testNewMainCalendarMovesBlocksThere() {
        let moved = CalendarBlocking.Target(accountID: "client", calendarID: "client-other")
        let changes = CalendarBlocking.plan(sources: [source("m1", "work")], placed: [placed("b1", "m1", client)],
                                            busy: [], targets: [work, moved], excluded: [])
        XCTAssertEqual(changes, [
            .delete(eventID: "b1"),
            .create(sourceKey: "m1", accountID: "client", calendarID: "client-other", start: t0, end: t0.addingTimeInterval(3600))
        ])
    }

    func testMarkerIsFoundInTheURLOrInTheNotes() throws {
        let key = "4A1B-uid@google.com@1800000000"
        let url = try XCTUnwrap(CalendarBlocking.markerURL(sourceKey: key))
        XCTAssertEqual(CalendarBlocking.sourceKey(url: url, notes: nil), key)
        XCTAssertEqual(CalendarBlocking.sourceKey(url: nil, notes: CalendarBlocking.note + "\n\n" + url.absoluteString), key)
        XCTAssertNil(CalendarBlocking.sourceKey(url: URL(string: "https://meet.google.com/abc-defg-hij"), notes: "Agenda"))
        XCTAssertNil(CalendarBlocking.sourceKey(url: URL(string: "diduny://block-notes?source=x"), notes: nil))
        XCTAssertNil(CalendarBlocking.sourceKey(url: URL(string: "diduny://block/other?source=x"), notes: nil))
    }

    func testAnInvitationCarryingTheMarkerIsNeverTreatedAsABlock() throws {
        let url = try XCTUnwrap(CalendarBlocking.markerURL(sourceKey: "k"))
        let notes = "diduny://block?source=k"
        XCTAssertEqual(CalendarBlocking.blockSourceKey(title: "Busy", hasGuests: false, writable: true, url: url, notes: nil), "k")
        XCTAssertNil(CalendarBlocking.blockSourceKey(title: "Busy", hasGuests: true, writable: true, url: url, notes: notes),
                     "An invitation must not be hidden or deleted")
        XCTAssertNil(CalendarBlocking.blockSourceKey(title: "Quarterly review", hasGuests: false, writable: true, url: nil, notes: notes))
        XCTAssertNil(CalendarBlocking.blockSourceKey(title: "Busy", hasGuests: false, writable: false, url: url, notes: nil))
    }

    func testMainCalendarIsThePickThenTheMacDefaultThenTheOneNamedLikeTheAccount() {
        let calendars: [CalendarChoice] = [
            .init(id: "g-team", title: "Team", source: "me@work.com", sourceID: "g", sourceKind: .calDAV),
            .init(id: "g-main", title: "me@work.com", source: "me@work.com", sourceID: "g", sourceKind: .calDAV),
            .init(id: "g-holidays", title: "Holidays", source: "me@work.com", sourceID: "g", sourceKind: .calDAV, readOnly: true),
            .init(id: "i-home", title: "Home", source: "iCloud", sourceID: "i", sourceKind: .iCloud),
            .init(id: "l-mac", title: "Calendar", source: "Default", sourceID: "l", sourceKind: .local)
        ]
        var accounts = CalendarAccount.accounts(from: calendars, defaultCalendarID: "i-home", picks: [:])
        XCTAssertEqual(accounts.map(\.id), ["g", "i", "l"])
        XCTAssertEqual(accounts.map(\.mainCalendarID), ["g-main", "i-home", "l-mac"])
        XCTAssertEqual(accounts.map(\.canBlock), [true, true, false], "Nobody else sees a calendar on this Mac")
        accounts = CalendarAccount.accounts(from: calendars, defaultCalendarID: nil, picks: ["g": "g-team", "i": "g-main"])
        XCTAssertEqual(accounts.map(\.mainCalendarID), ["g-team", "i-home", "l-mac"], "A pick from another account is ignored")
    }

    func testSettingsFromBeforeBlockingStayOffUntilTheOfferIsAnswered() throws {
        let saved = try JSONEncoder().encode(["version": 1])
        let old = try JSONDecoder().decode(CalendarConfiguration.self, from: saved)
        XCTAssertFalse(old.blocking)
        XCTAssertFalse(old.blockingOffered)
        // A new connection writes nothing until the person answers the offer.
        var fresh = CalendarConfiguration()
        XCTAssertFalse(fresh.blocking)
        XCTAssertFalse(fresh.blockingOffered)
        fresh.blocking = true
        let roundTrip = try JSONDecoder().decode(CalendarConfiguration.self, from: JSONEncoder().encode(fresh))
        XCTAssertTrue(roundTrip.blocking)
    }

    func testConnectionSendsShownCalendarsAndBlockingAccountsAndKeepsTheResult() async {
        let defaults = UserDefaults(suiteName: "CalendarBlocking-\(UUID())")!
        let snapshot = ScheduledCalendarSnapshot(calendars: [
            .init(id: "w", title: "Work", source: "me@work.com", sourceID: "work", sourceKind: .exchange),
            .init(id: "p", title: "Home", source: "iCloud", sourceID: "home", sourceKind: .iCloud)
        ], meetings: [])
        var requests: [CalendarBlockRequest] = []
        let connection = CalendarConnection(defaults: defaults, authorize: { true }, read: { _ in snapshot },
                                            syncBlocks: { request in
                                                requests.append(request)
                                                return CalendarBlockResult(blockedIn: ["m1": ["home"]])
                                            })
        await connection.connect()
        connection.answerBlockingOffer(enable: true)
        await settle(connection)
        XCTAssertEqual(requests.last?.sourceCalendars, ["w", "p"])
        XCTAssertEqual(requests.last?.targets, [.init(accountID: "work", calendarID: "w"), .init(accountID: "home", calendarID: "p")])
        XCTAssertEqual(connection.blockCount, 1)
        let meeting = CalendarMeeting(id: "w/1/single", calendarID: "w", title: "Standup", start: Date(), end: Date().addingTimeInterval(900),
                                      accountID: "work", blockKey: "m1")
        XCTAssertEqual(connection.blockedAccounts(for: meeting), ["home"])

        connection.setBlocks(into: "home", false)
        await settle(connection)
        XCTAssertEqual(requests.last?.targets, [.init(accountID: "work", calendarID: "w")])
        connection.setBlocked(meeting, false)
        await settle(connection)
        XCTAssertEqual(requests.last?.excluded, ["m1"])

        connection.updateBlocking { $0.blockWeeks = 2; $0.blockNote = false; $0.skipAllDay = false }
        await settle(connection)
        let request = try? XCTUnwrap(requests.last)
        XCTAssertEqual(request.map { $0.to.timeIntervalSince($0.from) }, 14 * 86400)
        XCTAssertEqual(request?.note, false)
        XCTAssertEqual(request?.skipAllDay, false)
        connection.disconnect()
    }

    func testRulesDecideWhichEventsGetBlocks() {
        let defaults = CalendarBlockRequest(sourceCalendars: [], targets: [], excluded: [], from: t0, to: t0)
        XCTAssertTrue(defaults.counts(allDay: false, free: false, canceled: false, declined: false))
        XCTAssertFalse(defaults.counts(allDay: true, free: false, canceled: false, declined: false))
        XCTAssertFalse(defaults.counts(allDay: false, free: true, canceled: false, declined: false))
        XCTAssertFalse(defaults.counts(allDay: false, free: false, canceled: false, declined: true))
        let all = CalendarBlockRequest(sourceCalendars: [], targets: [], excluded: [], from: t0, to: t0,
                                       skipFree: false, skipAllDay: false, skipDeclined: false)
        XCTAssertTrue(all.counts(allDay: true, free: true, canceled: false, declined: true))
        XCTAssertFalse(all.counts(allDay: false, free: false, canceled: true, declined: false), "Canceled events never block")
    }

    func testShorterHorizonStillFindsTheBlocksBeyondItSoTheyAreRemoved() {
        let request = CalendarBlockRequest(sourceCalendars: [], targets: [], excluded: [], from: t0,
                                           to: t0.addingTimeInterval(7 * 86400))
        XCTAssertEqual(request.placedTo, t0.addingTimeInterval(8 * 7 * 86400))
        let saved = CalendarBlocking.plan(sources: [], placed: [placed("far", "m9", home, from: 30 * 86400, to: 30 * 86400 + 3600)],
                                          busy: [], targets: [home], excluded: [])
        XCTAssertEqual(saved, [.delete(eventID: "far")])
    }

    func testBlockingRulesKeepTheirDefaultsInOldSettingsAndSnapTheHorizon() throws {
        let old = try JSONDecoder().decode(CalendarConfiguration.self, from: JSONEncoder().encode(["version": 1, "blockWeeks": 3]))
        XCTAssertTrue(old.blockNote)
        XCTAssertTrue(old.skipFree && old.skipAllDay && old.skipDeclined)
        XCTAssertTrue([2, 4].contains(old.blockWeeks))
    }

    private func meeting(_ id: String, _ account: String, from: Double = 0, to: Double = 3600, allDay: Bool = false,
                         declined: Bool = false, free: Bool = false) -> CalendarMeeting {
        CalendarMeeting(id: id, calendarID: account + "-main", title: id, start: t0.addingTimeInterval(from),
                        end: t0.addingTimeInterval(to), declined: declined, allDay: allDay,
                        accountID: account, blockKey: id, free: free)
    }

    private func request(_ targets: [CalendarBlocking.Target], skipDeclined: Bool = true) -> CalendarBlockRequest {
        CalendarBlockRequest(sourceCalendars: Set(targets.map(\.calendarID)), targets: targets, excluded: ["skipped"],
                             from: t0, to: t0.addingTimeInterval(28 * 86400), skipDeclined: skipDeclined)
    }

    func testPreviewShowsTheBlocksTheRulesPlaceAndSkipsTheRest() {
        let meetings = [meeting("standup", "work"), meeting("declined", "work", from: 7200, to: 9000, declined: true),
                        meeting("focus", "work", from: 10800, to: 12600, free: true), meeting("skipped", "work", from: 14400, to: 16200),
                        meeting("lunch", "home", from: 0, to: 3600)]
        let preview = CalendarBlocking.preview(meetings: meetings, request: request([work, home, client]))
        // Standup and lunch overlap fully, so work and home need no block from each other; client gets both.
        XCTAssertEqual(Set(preview.blocks.map(\.id)), ["standup|client", "lunch|client"])
        XCTAssertEqual(preview.blocking, ["standup", "lunch"])

        let withDeclined = CalendarBlocking.preview(meetings: meetings, request: request([work, home, client], skipDeclined: false))
        XCTAssertTrue(withDeclined.blocks.contains { $0.id == "declined|home" })
    }

    func testPreviewExampleDayIsTheFirstDayWithTwoMeetingsThatBlock() {
        var utc = Calendar(identifier: .gregorian)
        utc.timeZone = TimeZone(identifier: "UTC")!
        let day = 86400.0
        let meetings = [meeting("alone", "work"), meeting("a", "work", from: 2 * day, to: 2 * day + 1800),
                        meeting("b", "home", from: 2 * day + 3600, to: 2 * day + 5400)]
        let preview = CalendarBlocking.preview(meetings: meetings, request: request([work, home]))
        XCTAssertEqual(preview.exampleDay(calendar: utc), utc.startOfDay(for: t0.addingTimeInterval(2 * day)))
        XCTAssertEqual(CalendarBlocking.preview(meetings: [meetings[0]], request: request([work, home])).exampleDay(calendar: utc),
                       utc.startOfDay(for: t0))
        XCTAssertNil(CalendarBlocking.Preview().exampleDay())
    }

    func testLeftoverBlocksAreRemovedOnlyWhileBlockingIsOffAndDisconnectAlwaysRemoves() async {
        let defaults = UserDefaults(suiteName: "CalendarLeftovers-\(UUID())")!
        var removals = 0
        let connection = CalendarConnection(defaults: defaults, authorize: { true },
                                            read: { _ in ScheduledCalendarSnapshot(calendars: [], meetings: []) },
                                            removeBlocks: { _ in removals += 1; return 2 })
        await connection.connect()
        connection.answerBlockingOffer(enable: true)
        let whileOn = await connection.removeLeftoverBlocks()
        XCTAssertNil(whileOn)
        XCTAssertEqual(removals, 0)
        connection.setBlocking(false)
        await settle(connection)
        XCTAssertEqual(removals, 1)
        let whileOff = await connection.removeLeftoverBlocks()
        XCTAssertEqual(whileOff, 2)
        connection.disconnect()
        await settle(connection)
        XCTAssertEqual(removals, 3)
    }

    func testOwnNoteReachesTheRequestAndPlacedBlocksAreRewrittenOnce() async {
        let defaults = UserDefaults(suiteName: "CalendarNote-\(UUID())")!
        let snapshot = ScheduledCalendarSnapshot(calendars: [
            .init(id: "w", title: "Work", source: "me@work.com", sourceID: "work", sourceKind: .exchange)
        ], meetings: [])
        var requests: [CalendarBlockRequest] = []
        let connection = CalendarConnection(defaults: defaults, authorize: { true }, read: { _ in snapshot },
                                            syncBlocks: { requests.append($0); return .init() })
        await connection.connect()
        connection.answerBlockingOffer(enable: true)
        await settle(connection)
        XCTAssertEqual(requests.last?.noteText, CalendarBlocking.note)
        XCTAssertEqual(requests.last?.rewriteNotes, false)

        connection.updateBlocking { $0.blockNoteText = "  In another meeting  " }
        await settle(connection)
        XCTAssertEqual(requests.last?.noteText, "In another meeting")
        XCTAssertEqual(requests.last?.rewriteNotes, true)
        await connection.syncBlocksNow()
        XCTAssertEqual(requests.last?.rewriteNotes, false, "After one good pass the blocks carry the note")
        connection.disconnect()
    }

    func testNoteTextIgnoresTheMarkerAndRewrapping() {
        let url = CalendarBlocking.markerURL(sourceKey: "abc")
        let notes = CalendarBlocking.notes(text: "In another meeting", url: url)
        XCTAssertEqual(CalendarBlocking.noteText(in: notes), "In another meeting")
        XCTAssertEqual(CalendarBlocking.noteText(in: "In another\n meeting \n" + (url?.absoluteString ?? "")), "In another meeting")
        XCTAssertEqual(CalendarBlocking.noteText(in: nil), "")
        XCTAssertEqual(CalendarBlocking.sourceKey(url: nil, notes: notes), "abc")
    }

    // MARK: CAL-3 safety net (pins the notes format)

    func testNotesFormatIsTextBlankLineMarker() throws {
        let marker = try XCTUnwrap(CalendarBlocking.markerURL(sourceKey: "abc", owner: "ab12cd34"))
        XCTAssertEqual(CalendarBlocking.notes(text: "Focus", url: marker), "Focus\n\n" + marker.absoluteString)
    }

    func testBlockIsRecognisedByANotesMarkerWithoutURL() throws {
        let marker = try XCTUnwrap(CalendarBlocking.markerURL(sourceKey: "abc", owner: "ab12cd34"))
        XCTAssertEqual(CalendarBlocking.blockSourceKey(title: "Busy", hasGuests: false, writable: true, url: nil,
                                                       notes: "x\n\n" + marker.absoluteString), "abc")
        XCTAssertEqual(CalendarBlocking.owner(url: nil, notes: "x\n\n" + marker.absoluteString), "ab12cd34")
    }

    func testNoteTextOfAMarkerOnlyNoteIsEmpty() throws {
        let marker = try XCTUnwrap(CalendarBlocking.markerURL(sourceKey: "abc", owner: "ab12cd34"))
        XCTAssertEqual(CalendarBlocking.noteText(in: marker.absoluteString), "")
    }

    // MARK: CAL-3 — a server that drops the URL does not make blocks rewrite on every pass

    private func blockMarker(_ key: String = "abc") throws -> URL {
        try XCTUnwrap(CalendarBlocking.markerURL(sourceKey: key, owner: "ab12cd34"))
    }

    func testURLDroppedButMarkerInNotesNeedsNoRewrite() throws {
        let marker = try blockMarker()
        let notes = CalendarBlocking.notes(text: "Focus", url: marker)
        XCTAssertFalse(CalendarBlocking.needsRewrite(notes: notes, marker: marker, wanted: notes, rewriteNotes: false))
        XCTAssertFalse(CalendarBlocking.needsRewrite(notes: notes, marker: marker, wanted: notes, rewriteNotes: true))
    }

    func testMarkerMissingFromNotesNeedsRewrite() throws {
        let marker = try blockMarker()
        XCTAssertTrue(CalendarBlocking.needsRewrite(notes: "Focus", marker: marker,
                                                    wanted: CalendarBlocking.notes(text: "Focus", url: marker), rewriteNotes: false))
        XCTAssertTrue(CalendarBlocking.needsRewrite(notes: nil, marker: marker,
                                                    wanted: CalendarBlocking.notes(text: "Focus", url: marker), rewriteNotes: false))
    }

    func testMarkerOfAnotherSourceNeedsRewrite() throws {
        let marker = try blockMarker(), other = try blockMarker("other")
        XCTAssertTrue(CalendarBlocking.needsRewrite(notes: CalendarBlocking.notes(text: "Focus", url: other), marker: marker,
                                                    wanted: CalendarBlocking.notes(text: "Focus", url: marker), rewriteNotes: false))
        let unowned = try XCTUnwrap(CalendarBlocking.markerURL(sourceKey: "abc"))
        XCTAssertTrue(CalendarBlocking.needsRewrite(notes: CalendarBlocking.notes(text: "Focus", url: unowned), marker: marker,
                                                    wanted: CalendarBlocking.notes(text: "Focus", url: marker), rewriteNotes: false),
                      "a block placed before owners existed gets this copy's marker once")
    }

    func testNoteOffMarkerOnlyNotesAreStable() throws {
        let marker = try blockMarker()
        XCTAssertFalse(CalendarBlocking.needsRewrite(notes: marker.absoluteString, marker: marker,
                                                     wanted: marker.absoluteString, rewriteNotes: false))
    }

    func testNoteTurnedOffClearsTextOnce() throws {
        let marker = try blockMarker()
        XCTAssertTrue(CalendarBlocking.needsRewrite(notes: "Focus\n\n" + marker.absoluteString, marker: marker,
                                                    wanted: marker.absoluteString, rewriteNotes: false))
        XCTAssertFalse(CalendarBlocking.needsRewrite(notes: marker.absoluteString, marker: marker,
                                                     wanted: marker.absoluteString, rewriteNotes: false))
    }

    func testNoteTextChangeRewritesOnlyWhenPending() throws {
        let marker = try blockMarker()
        let old = "Old\n\n" + marker.absoluteString, new = "New\n\n" + marker.absoluteString
        XCTAssertFalse(CalendarBlocking.needsRewrite(notes: old, marker: marker, wanted: new, rewriteNotes: false),
                       "another Mac's note text is not fought over")
        XCTAssertTrue(CalendarBlocking.needsRewrite(notes: old, marker: marker, wanted: new, rewriteNotes: true))
    }

    func testRewrapByProviderIsNotAChange() throws {
        let marker = try blockMarker()
        let wanted = CalendarBlocking.notes(text: "In another meeting today", url: marker)
        let rewrapped = "In another\nmeeting\r\n today\n" + marker.absoluteString + "\n"
        XCTAssertFalse(CalendarBlocking.needsRewrite(notes: rewrapped, marker: marker, wanted: wanted, rewriteNotes: false))
        XCTAssertFalse(CalendarBlocking.needsRewrite(notes: rewrapped, marker: marker, wanted: wanted, rewriteNotes: true))
    }

    /// A server that drops the URL after each save: the block is written once (its notes lacked the
    /// marker), then never again.
    func testProviderThatDropsTheURLGetsOneSave() throws {
        let marker = try blockMarker()
        let wanted = CalendarBlocking.notes(text: "Focus", url: marker)
        var url: URL? = marker, notes: String? = "Focus" // placed by an older build: marker only in the URL
        var saves = 0
        for _ in 0 ..< 5 {
            if CalendarBlocking.needsRewrite(notes: notes, marker: marker, wanted: wanted, rewriteNotes: false) {
                url = marker; notes = wanted; saves += 1
                url = nil // the server drops it again
            }
        }
        XCTAssertEqual(saves, 1)
        XCTAssertNil(url)
        XCTAssertEqual(CalendarBlocking.sourceKey(url: url, notes: notes), "abc", "the block is still recognised")
    }

    // MARK: Several copies of Diduny (another Mac, or DEV next to the release build)

    private func owned(_ id: String, _ key: String, _ target: CalendarBlocking.Target, by owner: String?,
                       from: Double = 0, to: Double = 3600) -> CalendarBlocking.Placed {
        .init(eventID: id, sourceKey: key, accountID: target.accountID, calendarID: target.calendarID,
              start: t0.addingTimeInterval(from), end: t0.addingTimeInterval(to), owner: owner)
    }

    private var aliveM1: [String: (start: Date, end: Date)] { ["m1": (t0, t0.addingTimeInterval(3600))] }

    func testTwoCopiesWithDifferentRulesSettleWithNoChanges() {
        // Copy A blocks m1. Copy B excluded m1 and has a shorter horizon, so it would not place it itself.
        let blocks = [owned("b1", "m1", client, by: "a")]
        let a = CalendarBlocking.plan(sources: [source("m1", "work")], placed: blocks, busy: [], targets: [work, client],
                                      excluded: [], owner: "a", alive: aliveM1)
        let b = CalendarBlocking.plan(sources: [source("m1", "work")], placed: blocks, busy: [], targets: [work, client],
                                      excluded: ["m1"], owner: "b", alive: aliveM1)
        XCTAssertEqual(a, [])
        XCTAssertEqual(b, [], "B leaves A's block alone")
    }

    func testABlockOfAnotherCopyCountsSoNoSecondBlockIsMade() {
        let changes = CalendarBlocking.plan(sources: [source("m1", "work")], placed: [owned("b1", "m1", client, by: "a")],
                                            busy: [], targets: [work, client], excluded: [], owner: "b", alive: aliveM1)
        XCTAssertEqual(changes, [])
    }

    func testAnyCopyRemovesABlockWhoseEventIsGoneOrMovesItWithItsEvent() {
        let gone = CalendarBlocking.plan(sources: [], placed: [owned("b1", "m1", client, by: "a")], busy: [],
                                         targets: [work, client], excluded: [], owner: "b", alive: [:])
        XCTAssertEqual(gone, [.delete(eventID: "b1")])
        let moved = CalendarBlocking.plan(sources: [], placed: [owned("b1", "m1", client, by: "a", from: 600, to: 4200)],
                                          busy: [], targets: [work, client], excluded: ["m1"], owner: "b", alive: aliveM1)
        XCTAssertEqual(moved, [.move(eventID: "b1", start: t0, end: t0.addingTimeInterval(3600))])
    }

    func testTurningOffOrExcludingRemovesOnlyOwnAndUnownedBlocks() {
        let blocks = [owned("mine", "m1", client, by: "b"), owned("old", "m1", home, by: nil), owned("theirs", "m2", client, by: "a")]
        let alive = ["m1": (start: t0, end: t0.addingTimeInterval(3600)), "m2": (start: t0, end: t0.addingTimeInterval(3600))]
        let changes = CalendarBlocking.plan(sources: [], placed: blocks, busy: [], targets: [work, client, home],
                                            excluded: [], owner: "b", alive: alive)
        XCTAssertEqual(changes, [.delete(eventID: "mine"), .delete(eventID: "old")])
    }

    func testTwoCopiesThatBothPlacedABlockKeepTheSameOne() {
        let blocks = [owned("b1", "m1", client, by: "a"), owned("b2", "m1", client, by: "b")]
        for owner in ["a", "b"] {
            let changes = CalendarBlocking.plan(sources: [source("m1", "work")], placed: blocks, busy: [],
                                                targets: [work, client], excluded: [], owner: owner, alive: aliveM1)
            XCTAssertEqual(changes, [.delete(eventID: "b2")], "copy \(owner)")
        }
    }

    func testTheMarkerCarriesTheOwner() throws {
        let url = try XCTUnwrap(CalendarBlocking.markerURL(sourceKey: "k", owner: "ab12cd34"))
        XCTAssertEqual(CalendarBlocking.sourceKey(url: url, notes: nil), "k")
        XCTAssertEqual(CalendarBlocking.owner(url: nil, notes: CalendarBlocking.notes(text: "Busy", url: url)), "ab12cd34")
        XCTAssertNil(CalendarBlocking.owner(url: CalendarBlocking.markerURL(sourceKey: "k"), notes: nil))
    }

    func testOnlyTheMainCalendarMakesAnAccountBusy() {
        // A colleague's shared calendar in the home account has an event at the same time.
        var shared = meeting("colleague", "home")
        shared = CalendarMeeting(id: shared.id, calendarID: "home-shared", title: shared.title, start: shared.start,
                                 end: shared.end, accountID: "home", blockKey: "colleague")
        let preview = CalendarBlocking.preview(meetings: [meeting("standup", "work"), shared], request: request([work, home]))
        XCTAssertEqual(preview.blocks.map(\.id), ["standup|home"])
    }

    func testAnAllDayEventGetsAnAllDayBlock() {
        var vacation = source("v", "work", to: 86400)
        vacation.allDay = true
        let changes = CalendarBlocking.plan(sources: [vacation], placed: [], busy: [], targets: [work, client], excluded: [])
        XCTAssertEqual(changes, [.create(sourceKey: "v", accountID: "client", calendarID: "client-main", start: t0,
                                         end: t0.addingTimeInterval(86400), allDay: true)])
    }

    func testReconnectStartsWithBlockingOffKeepsTheRulesAndRemovesOnlyOwnBlocks() async {
        let defaults = UserDefaults(suiteName: "CalendarReconnect-\(UUID())")!
        var removedFor: [String?] = []
        var passes = 0
        let connection = CalendarConnection(defaults: defaults, authorize: { true },
                                            read: { _ in ScheduledCalendarSnapshot(calendars: [
                                                .init(id: "w", title: "Work", source: "me@work.com", sourceID: "work", sourceKind: .exchange)
                                            ], meetings: []) },
                                            syncBlocks: { _ in passes += 1; return .init() },
                                            removeBlocks: { removedFor.append($0); return 0 })
        await connection.connect()
        await settle(connection)
        XCTAssertFalse(connection.configuration.blocking)
        XCTAssertEqual(passes, 0, "Nothing is written before the offer is answered")
        connection.answerBlockingOffer(enable: true)
        connection.updateBlocking { $0.blockWeeks = 8; $0.noBlockEvents = ["m1"] }
        await settle(connection)
        connection.disconnect()
        await settle(connection)
        XCTAssertEqual(removedFor, [connection.blockOwner])
        passes = 0
        await connection.connect()
        await settle(connection)
        XCTAssertFalse(connection.configuration.blocking)
        XCTAssertTrue(connection.needsBlockingOffer)
        XCTAssertEqual(passes, 0)
        XCTAssertEqual(connection.configuration.blockWeeks, 8)
        XCTAssertEqual(connection.configuration.noBlockEvents, ["m1"])
        XCTAssertEqual(CalendarConnection(defaults: defaults, authorize: { true },
                                          read: { _ in ScheduledCalendarSnapshot(calendars: [], meetings: []) }).blockOwner,
                       connection.blockOwner, "The owner stays across launches")
    }

    /// Lets the pass a change started finish.
    func testReconnectWaitsForTheDisconnectCleanupAndKeepsItsError() async {
        struct Refused: Error {}
        let defaults = UserDefaults(suiteName: "CalendarDisconnect-\(UUID())")!
        var release: CheckedContinuation<Void, Never>?
        let connection = CalendarConnection(defaults: defaults, authorize: { true },
                                            read: { _ in ScheduledCalendarSnapshot(calendars: [], meetings: []) },
                                            removeBlocks: { _ in
                                                await withCheckedContinuation { release = $0 }
                                                throw Refused()
                                            })
        await connection.connect()
        connection.disconnect()
        while release == nil { await Task.yield() }
        await connection.connect()
        XCTAssertFalse(connection.configuration.connected)
        release?.resume()
        await settle(connection)
        XCTAssertNotNil(connection.error)
        await connection.connect()
        XCTAssertTrue(connection.configuration.connected)
    }

    private func settle(_ connection: CalendarConnection) async {
        for _ in 0..<40 {
            await Task.yield()
            while connection.busy || connection.blockSyncing { await Task.yield() }
        }
    }

    func testBlockingOffRemovesBlocksAndOldSettingsAskOnce() async throws {
        let defaults = UserDefaults(suiteName: "CalendarBlockingOffer-\(UUID())")!
        defaults.set(try JSONEncoder().encode(["version": 1, "connected": true] as [String: AnyCodable]), forKey: "calendar.connection.v1")
        let removed = expectation(description: "blocks removed")
        // Two accounts that can take blocks, so only the offer check can stop the writes.
        let snapshot = ScheduledCalendarSnapshot(calendars: [
            .init(id: "w", title: "Work", source: "me@work.com", sourceID: "work", sourceKind: .exchange),
            .init(id: "h", title: "Home", source: "iCloud", sourceID: "home", sourceKind: .iCloud)
        ], meetings: [])
        var writes = 0
        let connection = CalendarConnection(defaults: defaults, authorize: { true },
                                            read: { _ in snapshot },
                                            syncBlocks: { _ in writes += 1; return .init() },
                                            removeBlocks: { _ in removed.fulfill(); return 3 })
        await connection.refresh()
        await settle(connection)
        XCTAssertFalse(connection.calendars.isEmpty)
        XCTAssertTrue(connection.needsBlockingOffer)
        await connection.syncBlocksNow()
        XCTAssertEqual(writes, 0, "No writes before the offer is answered")
        connection.answerBlockingOffer(enable: false)
        XCTAssertFalse(connection.needsBlockingOffer)
        XCTAssertFalse(connection.configuration.blocking)
        await fulfillment(of: [removed], timeout: 2)

        // Control: once blocking is on, the same connection writes.
        connection.setBlocking(true)
        await settle(connection)
        XCTAssertGreaterThan(writes, 0)
    }

    func testDirectionalPlanPlacesOnlyAllowedTargetsAndDeletesDisabledDirections() {
        let allowed: [String: Set<String>] = [
            "home": ["work"],
            "work": [],
            "client": ["home", "work"]
        ]
        let sources = [source("m-home", "home"), source("m-work", "work"), source("m-client", "client")]
        // A stale block from home -> client should be deleted because client is no longer allowed for home.
        let existing = [placed("stale", "m-home", client)]
        let changes = CalendarBlocking.plan(sources: sources, placed: existing, busy: [],
                                            targets: [work, client, home], excluded: [],
                                            allowedTargets: allowed)
        XCTAssertEqual(changes, [
            .delete(eventID: "stale"),
            .create(sourceKey: "m-client", accountID: "home", calendarID: "home-main", start: t0, end: t0.addingTimeInterval(3600)),
            .create(sourceKey: "m-client", accountID: "work", calendarID: "work-main", start: t0, end: t0.addingTimeInterval(3600)),
            .create(sourceKey: "m-home", accountID: "work", calendarID: "work-main", start: t0, end: t0.addingTimeInterval(3600))
        ])
    }

    func testDirectionalPreviewFollowsAllowedTargetsAndMarksBlockedMeetings() {
        let meetings = [meeting("dentist", "home"), meeting("standup", "work", from: 7200, to: 9000)]
        var req = request([work, home, client])
        req.allowedTargets = ["home": ["work"], "work": []]
        let preview = CalendarBlocking.preview(meetings: meetings, request: req)
        XCTAssertEqual(preview.blocks.map(\.id), ["dentist|work"])
        XCTAssertEqual(preview.blocking, ["dentist"])
    }

    func testBlockTargetsPersistAndDefaultToEmptyInOldSettings() throws {
        let old = try JSONDecoder().decode(CalendarConfiguration.self, from: JSONEncoder().encode(["version": 1]))
        XCTAssertEqual(old.blockTargets, [:])

        var config = CalendarConfiguration()
        config.blockTargets = ["home": ["work"], "client": []]
        let roundTrip = try JSONDecoder().decode(CalendarConfiguration.self, from: JSONEncoder().encode(config))
        XCTAssertEqual(roundTrip.blockTargets, ["home": ["work"], "client": []])
    }

    func testConnectionDirectionalTargetRulesUpdateRequestAndNormalizeWhenAllSelected() async {
        let defaults = UserDefaults(suiteName: "CalendarDirections-\(UUID())")!
        let snapshot = ScheduledCalendarSnapshot(calendars: [
            .init(id: "w", title: "Work", source: "me@work.com", sourceID: "work", sourceKind: .exchange),
            .init(id: "c", title: "Client", source: "me@client.com", sourceID: "client", sourceKind: .calDAV),
            .init(id: "h", title: "Home", source: "iCloud", sourceID: "home", sourceKind: .iCloud)
        ], meetings: [])
        var requests: [CalendarBlockRequest] = []
        let connection = CalendarConnection(defaults: defaults, authorize: { true }, read: { _ in snapshot },
                                            syncBlocks: { requests.append($0); return .init() })
        await connection.connect()
        connection.answerBlockingOffer(enable: true)
        await settle(connection)

        XCTAssertTrue(connection.blocks(from: "home", into: "work"))
        XCTAssertTrue(connection.blocks(from: "home", into: "client"))
        XCTAssertFalse(connection.blocks(from: "home", into: "home"))
        XCTAssertEqual(connection.activeBlockTargets(from: "home").map(\.id), ["work", "client"])

        connection.setBlocks(from: "home", into: "client", false)
        await settle(connection)
        XCTAssertEqual(connection.configuration.blockTargets["home"], ["work"])
        XCTAssertTrue(connection.blocks(from: "home", into: "work"))
        XCTAssertFalse(connection.blocks(from: "home", into: "client"))
        XCTAssertEqual(requests.last?.allowedTargets["home"], ["work"])

        connection.setBlocks(from: "home", into: "client", true)
        await settle(connection)
        XCTAssertNil(connection.configuration.blockTargets["home"], "Selecting every eligible target resets to default all-targets")

        connection.setAllBlockTargets(from: "work", enabled: false)
        await settle(connection)
        XCTAssertEqual(connection.configuration.blockTargets["work"], [])
        XCTAssertTrue(connection.activeBlockTargets(from: "work").isEmpty)
        XCTAssertEqual(requests.last?.allowedTargets["work"], [])

        connection.setAllBlockTargets(from: "work", enabled: true)
        await settle(connection)
        XCTAssertNil(connection.configuration.blockTargets["work"])
        XCTAssertEqual(connection.activeBlockTargets(from: "work").map(\.id), ["client", "home"])

        // Hiding an account in Calendar removes it from both sources and targets.
        let homeAccount = try! XCTUnwrap(connection.accounts.first { $0.id == "home" })
        connection.setShown(homeAccount, false)
        await settle(connection)
        XCTAssertFalse(connection.blocks(into: homeAccount))
        XCTAssertFalse(connection.blocks(from: "work", into: "home"))
        XCTAssertEqual(connection.eligibleBlockTargets(from: "work").map(\.id), ["client"])
        XCTAssertEqual(requests.last?.targets.map(\.accountID), ["work", "client"])

        connection.disconnect()
    }

    func testLegacyNoBlockAccountsMigratesIntoDirectionalTargets() async throws {
        let defaults = UserDefaults(suiteName: "CalendarLegacyMigrate-\(UUID())")!
        var saved = CalendarConfiguration()
        saved.connected = true
        saved.selected = ["w", "c", "h"]
        saved.noBlockAccounts = ["client"]
        defaults.set(try JSONEncoder().encode(saved), forKey: "calendar.connection.v1")

        let snapshot = ScheduledCalendarSnapshot(calendars: [
            .init(id: "w", title: "Work", source: "me@work.com", sourceID: "work", sourceKind: .exchange),
            .init(id: "c", title: "Client", source: "me@client.com", sourceID: "client", sourceKind: .calDAV),
            .init(id: "h", title: "Home", source: "iCloud", sourceID: "home", sourceKind: .iCloud)
        ], meetings: [])
        let connection = CalendarConnection(defaults: defaults, authorize: { true }, read: { _ in snapshot })
        await connection.refresh()
        await settle(connection)

        XCTAssertTrue(connection.configuration.noBlockAccounts.isEmpty)
        XCTAssertEqual(connection.configuration.blockTargets["work"], ["home"])
        XCTAssertEqual(connection.configuration.blockTargets["home"], ["work"])
        XCTAssertNil(connection.configuration.blockTargets["client"], "Client still blocks all other accounts")
        XCTAssertFalse(connection.blocks(from: "work", into: "client"))
        XCTAssertTrue(connection.blocks(from: "work", into: "home"))
        connection.disconnect()
    }

    func testBlockPreviewShowsFullDayInExampleWhileCountingOnlyFutureBlocks() async throws {
        let defaults = UserDefaults(suiteName: "CalendarFullDayPreview-\(UUID())")!
        let snapshot = ScheduledCalendarSnapshot(calendars: [
            .init(id: "w", title: "Work", source: "me@work.com", sourceID: "work", sourceKind: .exchange),
            .init(id: "h", title: "Home", source: "iCloud", sourceID: "home", sourceKind: .iCloud)
        ], meetings: [])
        // A fixed clock at noon, so the test does not depend on when it runs.
        let dayStart = Calendar.current.startOfDay(for: Date())
        let now = dayStart.addingTimeInterval(12 * 3600)
        let morning = CalendarMeeting(id: "morning", calendarID: "w", title: "Morning",
                                      start: dayStart.addingTimeInterval(60), end: dayStart.addingTimeInterval(120),
                                      accountID: "work", blockKey: "morning")
        let future = CalendarMeeting(id: "future", calendarID: "w", title: "Future",
                                     start: now.addingTimeInterval(3600), end: now.addingTimeInterval(5400),
                                     accountID: "work", blockKey: "future")
        var readFrom: Date?
        let connection = CalendarConnection(defaults: defaults, authorize: { true }, read: { _ in snapshot },
                                            readRange: { _, from, _ in readFrom = from; return [morning, future] })
        await connection.connect()
        await settle(connection)

        let raw = await connection.blockPreview(now: now)
        let result = try XCTUnwrap(raw)
        XCTAssertEqual(readFrom, dayStart)
        XCTAssertEqual(Set(result.example.blocks.map(\.sourceKey)), ["morning", "future"])
        XCTAssertEqual(Set(result.preview.blocks.map(\.sourceKey)), ["future"])
        connection.disconnect()
    }
}

/// Mixed JSON values for hand-written saved settings.
private enum AnyCodable: Encodable, ExpressibleByIntegerLiteral, ExpressibleByBooleanLiteral {
    case int(Int), bool(Bool)
    init(integerLiteral value: Int) { self = .int(value) }
    init(booleanLiteral value: Bool) { self = .bool(value) }
    func encode(to encoder: Encoder) throws {
        var container = encoder.singleValueContainer()
        switch self {
        case let .int(value): try container.encode(value)
        case let .bool(value): try container.encode(value)
        }
    }
}
