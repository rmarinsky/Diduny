import Foundation
import Observation

enum CalendarSourceKind: Sendable {
    case local, exchange, calDAV, iCloud, subscribed, birthdays, unknown

    var label: String {
        switch self {
        case .local: String(localized: "On this Mac")
        case .exchange: "Exchange"
        case .calDAV: String(localized: "CalDAV account")
        case .iCloud: "iCloud"
        case .subscribed: String(localized: "Calendar subscriptions")
        case .birthdays: String(localized: "Birthdays")
        case .unknown: String(localized: "Calendar account")
        }
    }
}

struct CalendarChoice: Identifiable, Equatable, Sendable {
    let id: String
    let title: String
    let source: String
    var sourceID: String = ""
    var eligibleForSuggestion: Bool = true
    var sourceKind: CalendarSourceKind = .unknown
    var colorRGB: UInt32? = nil
    var readOnly = false
    var subscription = false
    var birthday = false
    var displaySource: String {
        let generic = ["", "default", "other", "subscribed calendars"]
        return sourceKind == .local || generic.contains(source.trimmingCharacters(in: .whitespacesAndNewlines).lowercased())
            ? sourceKind.label : source
    }

    var detailLabel: String {
        if birthday { return String(localized: "Birthday calendar") }
        if subscription { return String(localized: "Subscribed calendar") }
        if readOnly { return String(localized: "Read-only calendar") }
        return String(localized: "Editable calendar")
    }

    var suggested: Bool {
        let name = title.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        // Exchange can expose these as ordinary editable calendars.
        let serviceNames: Set<String> = ["birthdays", "holidays", "дні народження",
                                         "свята", "свята (україна)", "свята в україні"]
        return eligibleForSuggestion && !serviceNames.contains(name)
    }
}

struct ScheduledCalendarSnapshot: Sendable {
    let calendars: [CalendarChoice]
    let meetings: [CalendarMeeting]
    var defaultCalendarID: String? = nil
}

struct CalendarConfiguration: Codable, Equatable {
    enum ReminderStyle: String, CaseIterable { case fullScreen, window, off }

    var version = 1
    var connected = false
    var selected: Set<String> = []
    var displayMinutes = 60
    /// Minutes before the start for the compact heads-up; 0 turns it off. The start reminder
    /// (`reminderStyle`) always comes at the start time.
    var reminderMinutes = 5
    var popup = false
    var fullScreen = true
    var recordOnJoin = true
    /// Retired as the engine choice (8A); the settings migration moved `true` to "Starts in: This Mac".
    var localRecording = true
    var repeatDuringMeeting = true
    /// nil opens meeting links with the system's default browser.
    var browserBundleID: String? = nil
    var openInApps = false
    var hideNames = false
    var showTomorrow = true
    var showWithoutLink = true
    /// Agendas, places and attendees are read and shown, and past recordings are linked. On by
    /// default for every connected calendar; can be turned off in Calendar & Meetings.
    var eventDetails = true
    var ledger = CalendarReminderLedger()
    /// A meeting in one account makes its time "Busy" in the other accounts. Off until the person
    /// answers the offer, also after Disconnect and Connect, so nothing is written without consent.
    var blocking = false
    var blockingOffered = false
    /// Account ID → the name the person gave it.
    var accountNames: [String: String] = [:]
    /// Account ID → the calendar the person picked for blocks.
    var mainCalendars: [String: String] = [:]
    var noBlockAccounts: Set<String> = []
    /// Source account ID → target account IDs its meetings block into. Absent means every eligible target; empty blocks none.
    var blockTargets: [String: Set<String>] = [:]
    /// Occurrences the person chose not to block (`CalendarMeeting.blockKey`).
    var noBlockEvents: Set<String> = []
    /// Off: blocks are only "Busy", with empty notes.
    var blockNote = true
    var skipFree = true
    var skipAllDay = true
    var skipDeclined = true
    /// How many weeks ahead blocks are placed: 1, 2, 4 or 8.
    var blockWeeks = 4
    /// The person's own note for blocks. Empty uses Diduny's note.
    var blockNoteText = ""
    /// The note changed here and placed blocks do not carry it yet. Saved, so a quit does not lose it.
    var blockNotePending = false
    var effectiveBlockNote: String {
        String(blockNoteText.trimmingCharacters(in: .whitespacesAndNewlines).prefix(CalendarBlocking.noteLimit)).nilIfBlank
            ?? CalendarBlocking.note
    }
    /// Settings saved before the early reminder existed get the new defaults once.
    var migratedToEarlyReminder = true

    var reminderStyle: ReminderStyle {
        get { fullScreen ? .fullScreen : popup ? .window : .off }
        set { fullScreen = newValue == .fullScreen; popup = newValue == .window }
    }

    init() {}

    /// Saved settings from older releases lack newer keys; each missing key keeps its default.
    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        func value<T: Decodable>(_ key: CodingKeys, _ fallback: T) throws -> T {
            try container.decodeIfPresent(T.self, forKey: key) ?? fallback
        }
        let defaults = Self()
        version = try value(.version, defaults.version)
        connected = try value(.connected, defaults.connected)
        selected = try value(.selected, defaults.selected)
        // Values outside the current pickers snap to the nearest choice instead of showing blank.
        displayMinutes = Self.nearest(try value(.displayMinutes, defaults.displayMinutes), in: [15, 60, 1440])
        reminderMinutes = Self.nearest(try value(.reminderMinutes, defaults.reminderMinutes), in: [0, 1, 5, 15, 60])
        popup = try value(.popup, defaults.popup)
        fullScreen = try value(.fullScreen, defaults.fullScreen)
        recordOnJoin = try value(.recordOnJoin, defaults.recordOnJoin)
        localRecording = try value(.localRecording, defaults.localRecording)
        repeatDuringMeeting = try value(.repeatDuringMeeting, defaults.repeatDuringMeeting)
        browserBundleID = try container.decodeIfPresent(String.self, forKey: .browserBundleID)
        openInApps = try value(.openInApps, defaults.openInApps)
        hideNames = try value(.hideNames, defaults.hideNames)
        showTomorrow = try value(.showTomorrow, defaults.showTomorrow)
        showWithoutLink = try value(.showWithoutLink, defaults.showWithoutLink)
        eventDetails = try value(.eventDetails, defaults.eventDetails)
        ledger = try value(.ledger, defaults.ledger)
        blocking = try value(.blocking, false)
        blockingOffered = try value(.blockingOffered, false)
        accountNames = try value(.accountNames, defaults.accountNames)
        mainCalendars = try value(.mainCalendars, defaults.mainCalendars)
        noBlockAccounts = try value(.noBlockAccounts, defaults.noBlockAccounts)
        blockTargets = try value(.blockTargets, defaults.blockTargets)
        noBlockEvents = try value(.noBlockEvents, defaults.noBlockEvents)
        blockNote = try value(.blockNote, defaults.blockNote)
        skipFree = try value(.skipFree, defaults.skipFree)
        skipAllDay = try value(.skipAllDay, defaults.skipAllDay)
        skipDeclined = try value(.skipDeclined, defaults.skipDeclined)
        blockWeeks = Self.nearest(try value(.blockWeeks, defaults.blockWeeks), in: CalendarBlocking.weekChoices)
        blockNoteText = try value(.blockNoteText, defaults.blockNoteText)
        blockNotePending = try value(.blockNotePending, defaults.blockNotePending)
        if !(try value(.migratedToEarlyReminder, false)) {
            // "At start time" was the old single reminder; it is now the full-screen one, plus the heads-up.
            if reminderMinutes == 0 { reminderMinutes = defaults.reminderMinutes }
            recordOnJoin = true
        }
        migratedToEarlyReminder = true
    }

    private static func nearest(_ value: Int, in choices: [Int]) -> Int {
        choices.min { abs($0 - value) < abs($1 - value) } ?? value
    }
}

@MainActor @Observable final class CalendarConnection {
    private(set) var configuration = CalendarConfiguration()
    private(set) var calendars: [CalendarChoice] = []
    private(set) var meetings: [CalendarMeeting] = []
    private(set) var fetchedAt: Date?
    private(set) var menuClock = Date()
    private(set) var busy = false
    private(set) var error: String?
    private(set) var defaultCalendarID: String?
    /// Block key → accounts that hold its Busy block, from the last blocking pass.
    private(set) var blockedIn: [String: Set<String>] = [:]
    private(set) var blockCount = 0
    private(set) var blockError: String?
    private(set) var blockSyncing = false
    private var blockSyncAgain = false
    /// +1 whenever calendar data may differ: a read with a different snapshot, a store change, a browser
    /// calendar change, or a block pass that changed blocks. Views reload on it instead of on every read (CAL-1).
    private(set) var changeRevision = 0
    @ObservationIgnored private var lastSnapshot: SnapshotKey?
    @ObservationIgnored private var lastBlockPassAt: Date?
    @ObservationIgnored private var lastBlockPassFailed = false
    @ObservationIgnored private let clock: () -> Date
    /// Quiet time after the last `EKEventStoreChanged` of a burst before one read and one pass (CAL-2).
    @ObservationIgnored private let storeChangeDelay: Duration
    @ObservationIgnored private var storeChangeTask: Task<Void, Never>?
    /// A refresh was asked for while a read ran: one more read follows it (CAL-2). `force` is kept.
    @ObservationIgnored private var refreshAgain = false
    @ObservationIgnored private var refreshAgainForced = false
    @ObservationIgnored private var blockLoopGuard = CalendarBlockLoopGuard()

    /// What a read shows; an equal key means nothing visible changed.
    private struct SnapshotKey: Equatable {
        var calendars: [CalendarChoice]
        var defaultCalendarID: String?
        var meetings: [CalendarMeeting]
        var selected: Set<String>
    }
    /// Counts note edits, so a pass clears `blockNotePending` only for the note it applied.
    private var blockNoteRevision = 0
    /// Meeting, record, and the reminder's per-meeting pick (nil: Settings › Modes decides, 8A).
    var onJoin: ((CalendarMeeting, Bool, Bool?) -> Void)?
    var onReminder: (([CalendarMeeting]) -> Void)?
    var onEarlyReminder: (([CalendarMeeting]) -> Void)?
    private let defaults: UserDefaults
    private let authorize: () async throws -> Bool
    private let read: (Set<String>?) async throws -> ScheduledCalendarSnapshot
    private let readRange: (Set<String>, Date, Date) async throws -> [CalendarMeeting]
    private let syncBlocks: (CalendarBlockRequest) async throws -> CalendarBlockResult
    /// Removes the blocks of one owner (and those without one), or all of them for nil.
    private let removeBlocks: (String?) async throws -> Int
    /// This copy of Diduny in the blocks it places, so DEV, the release build and another Mac each
    /// change only their own blocks. Random, so it says nothing about the Mac to people who see a block.
    @ObservationIgnored let blockOwner: String
    /// Called after a calendar read that counted as a change.
    var onRefresh: (() -> Void)?
    /// Called once per burst of calendar store changes, after its read, changed or not: the change may be
    /// outside the 8 days a read compares (the app runs the recording linker on it, CAL-2).
    var onStoreChange: (() -> Void)?
    /// Called every 15 seconds while the connection runs.
    var onTick: (() -> Void)?
    /// Browser-calendar events for a date range. The app wires this; tests leave it empty.
    var browserMeetings: (Date, Date) -> [CalendarMeeting] = { _, _ in [] }
    /// Same 60-second pass as the Mac calendar refresh. The browser read has its own one-minute gate.
    var refreshBrowserCalendar: (() -> Void)?
    private var generation = UUID()
    private var polling: Task<Void, Never>?
    private static let key = "calendar.connection.v1"
    private static let ownerKey = "calendar.blockOwner"

    init(defaults: UserDefaults, authorize: @escaping () async throws -> Bool,
         read: @escaping (Set<String>?) async throws -> ScheduledCalendarSnapshot,
         readRange: @escaping (Set<String>, Date, Date) async throws -> [CalendarMeeting] = { _, _, _ in [] },
         syncBlocks: @escaping (CalendarBlockRequest) async throws -> CalendarBlockResult = { _ in CalendarBlockResult() },
         removeBlocks: @escaping (String?) async throws -> Int = { _ in 0 },
         clock: @escaping () -> Date = Date.init,
         storeChangeDelay: Duration = .milliseconds(1500)) {
        self.defaults = defaults; self.authorize = authorize; self.read = read; self.readRange = readRange
        self.syncBlocks = syncBlocks; self.removeBlocks = removeBlocks; self.clock = clock
        self.storeChangeDelay = storeChangeDelay
        if let owner = defaults.string(forKey: Self.ownerKey) {
            blockOwner = owner
        } else {
            blockOwner = String(UUID().uuidString.replacingOccurrences(of: "-", with: "").prefix(8)).lowercased()
            defaults.set(blockOwner, forKey: Self.ownerKey)
        }
        if let data = defaults.data(forKey: Self.key) {
            if let saved = try? JSONDecoder().decode(CalendarConfiguration.self, from: data), saved.version == 1 {
                configuration = saved
            } else { error = String(localized: "The saved calendar connection could not be restored. Connect again.") }
        }
    }

    func connect() async {
        guard !busy, !configuration.connected else { return }
        generation = UUID(); let request = generation
        busy = true; error = nil
        do {
            guard try await authorize() else {
                if request == generation { busy = false; error = String(localized: "Calendar access was not granted. Allow Diduny in System Settings → Privacy & Security → Calendars, then connect again.") }
                return
            }
            guard request == generation else { return }
            configuration.connected = true
            persist()
            busy = false
            await refresh(selectInitialCalendars: true)
        } catch {
            guard request == generation else { return }
            busy = false; self.error = error.localizedDescription
        }
    }

    func disconnect() {
        // Blocks would stay busy in other calendars with nobody to update them. Also with blocking off:
        // another Mac or a failed removal can leave some.
        // `busy` holds off connect() until the cleanup ends, so its error is not lost to a new connection.
        let request = UUID()
        // The blocking rules stay for the next connection; blocking itself is off until the person turns it on.
        let old = configuration
        generation = request; configuration = CalendarConfiguration()
        configuration.accountNames = old.accountNames; configuration.mainCalendars = old.mainCalendars
        configuration.blockTargets = old.blockTargets; configuration.noBlockEvents = old.noBlockEvents
        configuration.blockNote = old.blockNote; configuration.blockNoteText = old.blockNoteText
        configuration.skipFree = old.skipFree; configuration.skipAllDay = old.skipAllDay
        configuration.skipDeclined = old.skipDeclined; configuration.blockWeeks = old.blockWeeks
        blockedIn = [:]; blockCount = 0; blockError = nil
        persist()
        meetings = []; calendars = []; fetchedAt = nil; busy = true; error = nil
        lastSnapshot = nil; lastBlockPassAt = nil; lastBlockPassFailed = false
        storeChangeTask?.cancel(); storeChangeTask = nil
        refreshAgain = false; refreshAgainForced = false
        Task { [removeBlocks, blockOwner] in
            await waitForBlockSync()
            var failed = false
            do { _ = try await removeBlocks(blockOwner) } catch { failed = true }
            guard generation == request else { return }
            busy = false
            if failed {
                // Shown while disconnected. After connecting, blocking is on and leftover removal shows once it is off.
                self.error = String(localized: "Diduny could not remove its Busy blocks. Connect again, turn off Busy blocks, and remove the leftover blocks.")
            }
        }
    }

    func selectCalendar(_ id: String, selected: Bool) {
        guard calendars.contains(where: { $0.id == id }) else { return }
        if selected { configuration.selected.insert(id) } else { configuration.selected.remove(id) }
        meetings.removeAll { !configuration.selected.contains($0.calendarID) }
        persist()
        Task { await refresh() }
    }

    func updatePreferences(_ update: (inout CalendarConfiguration) -> Void) {
        update(&configuration)
        configuration.displayMinutes = max(0, min(1440, configuration.displayMinutes))
        configuration.reminderMinutes = max(0, min(60, configuration.reminderMinutes))
        persist()
    }

    /// Reads the calendar. Only a read that shows something different (or `force`, or the first
    /// selection) re-assigns the rows, runs the linker hook and plans Busy blocks again (CAL-1).
    /// Returns whether it counted as a change; false on every early return and on failure.
    /// A call during a running read is not lost: one more read runs after it (CAL-2).
    @discardableResult
    func refresh(selectInitialCalendars: Bool = false, force: Bool = false) async -> Bool {
        guard configuration.connected else { return false }
        if busy {
            refreshAgain = true
            refreshAgainForced = refreshAgainForced || force
            return false
        }
        let request = generation
        busy = true
        do {
            let snapshot = try await read(selectInitialCalendars ? nil : configuration.selected)
            guard request == generation, configuration.connected else { return false }
            // Assigned only when different: observers of these re-render on every assignment.
            if calendars != snapshot.calendars { calendars = snapshot.calendars }
            if defaultCalendarID != snapshot.defaultCalendarID { defaultCalendarID = snapshot.defaultCalendarID }
            fetchedAt = clock(); error = nil; busy = false
            if selectInitialCalendars {
                configuration.selected = Set(calendars.filter(\.suggested).map(\.id)); persist()
            }
            migrateNoBlockAccountsIfNeeded()
            keepMainCalendars()
            let shown = snapshot.meetings.filter { configuration.selected.contains($0.calendarID) }.map(allowedDetails)
            let key = SnapshotKey(calendars: snapshot.calendars, defaultCalendarID: snapshot.defaultCalendarID,
                                  meetings: shown, selected: configuration.selected)
            let changed = force || selectInitialCalendars || key != lastSnapshot
            if changed {
                meetings = shown
                lastSnapshot = key
                changeRevision += 1
            }
            deliverReminders()
            Log.app.info("[Calendar] read changed=\(changed, privacy: .public) meetings=\(shown.count, privacy: .public)")
            if changed {
                onRefresh?()
                Task { await self.syncBlocksNow() }
            }
            let again = await refreshIfAskedAgain()
            return changed || again
        } catch {
            guard request == generation else { return false }
            busy = false; self.error = error.localizedDescription
            fetchedAt = nil // Old rows remain visible, but cannot trigger reminders or Join.
            lastSnapshot = nil // The next good read counts as a change.
            return await refreshIfAskedAgain()
        }
    }

    /// The read asked for while the last one ran.
    private func refreshIfAskedAgain() async -> Bool {
        guard refreshAgain else { return false }
        let force = refreshAgainForced
        refreshAgain = false; refreshAgainForced = false
        return await refresh(force: force)
    }

    /// The browser calendar has other events: views reload.
    func browserMeetingsChanged() { changeRevision += 1 }

    /// `EKEventStoreChanged`: one read and one Busy block pass after the burst ends (CAL-2).
    /// The pass runs also when the 8-day read is equal, since the change may be weeks ahead. It is
    /// skipped while `CalendarBlockLoopGuard` pauses store-triggered passes.
    func storeChanged() {
        changeRevision += 1
        storeChangeTask?.cancel()
        storeChangeTask = Task { [weak self, storeChangeDelay] in
            do { try await Task.sleep(for: storeChangeDelay) } catch { return }
            guard let self, !Task.isCancelled else { return }
            await self.refresh()
            if self.blockLoopGuard.allowsStoreTriggeredPass(now: self.clock()) {
                await self.syncBlocksNow()
            }
            self.onStoreChange?()
        }
    }

    var hasFreshSnapshot: Bool {
        guard configuration.connected, let fetchedAt else { return false }
        return (0...300).contains(clock().timeIntervalSince(fetchedAt))
    }

    var currentMeetings: [CalendarMeeting] {
        guard hasFreshSnapshot else { return [] }
        return meetings.filter { configuration.selected.contains($0.calendarID) && $0.canRemind && $0.end > Date() }
            .sorted { $0.start < $1.start }
    }

    /// Meetings of the selected calendars in any date range, e.g. to link past recordings.
    /// A browser calendar read is added beside them.
    func readMeetings(from: Date, to: Date) async throws -> [CalendarMeeting] {
        let eventKit = configuration.connected ? try await readRange(configuration.selected, from, to).map(allowedDetails) : []
        return CalendarMeetingMerge.merging(eventKit, with: browserMeetings(from, to))
    }

    func setEventDetails(_ enabled: Bool) async {
        configuration.eventDetails = enabled
        persist()
        meetings = meetings.map(allowedDetails) // Hide at once, even if the next read fails.
        await refresh()
    }

    private func allowedDetails(_ meeting: CalendarMeeting) -> CalendarMeeting {
        guard !configuration.eventDetails else { return meeting }
        var meeting = meeting
        meeting.notes = nil
        meeting.location = nil
        meeting.attendees = nil
        meeting.myResponse = nil
        return meeting
    }

    /// Unlike `currentMeetings`, keeps ended meetings so the menu can show the whole day.
    /// Browser events for today and tomorrow are included even when the Mac calendar snapshot is stale.
    var agendaMeetings: [CalendarMeeting] {
        let eventKit = hasFreshSnapshot
            ? meetings.filter { configuration.selected.contains($0.calendarID) && $0.canRemind }
            : []
        let today = Calendar.current.startOfDay(for: Date())
        let end = Calendar.current.date(byAdding: .day, value: 2, to: today) ?? today
        return CalendarMeetingMerge.merging(eventKit, with: browserMeetings(today, end).filter(\.canRemind))
    }

    /// `local` overrides the calendar default for this meeting only.
    @discardableResult
    func join(_ meeting: CalendarMeeting, record: Bool, local: Bool? = nil) -> Bool {
        guard let current = currentMeetings.first(where: { $0.id == meeting.id }),
              current.start == meeting.start, current.meetingURL == meeting.meetingURL,
              current.meetingURL.map(CalendarMeeting.isJoinURL) ?? record,
              let onJoin else { return false }
        acknowledge([current])
        onJoin(current, record, local)
        return true
    }

    /// Joined or dismissed: the meeting-now screen is not offered again for this occurrence.
    func acknowledge(_ meetings: [CalendarMeeting]) {
        guard !meetings.isEmpty else { return }
        for meeting in meetings { configuration.ledger.acknowledge(meeting, at: Date()) }
        persist()
    }

    func snooze(_ meetings: [CalendarMeeting], minutes: Int) {
        let until = Date().addingTimeInterval(TimeInterval(minutes * 60))
        for meeting in meetings { configuration.ledger.snooze(meeting, until: until) }
        persist()
    }

    /// The call detector saw a call: meetings running now or starting within five minutes count as joined.
    func acknowledgeMeetingsInProgress(now: Date = Date()) {
        acknowledge(currentMeetings.filter { $0.start <= now.addingTimeInterval(300) && $0.end > now })
    }

    /// After wake or unlock a meeting that is still running and not joined is offered again.
    func resetReminderSession() {
        configuration.ledger.resetSession()
        deliverReminders()
    }

    private(set) var isScreenLocked = false

    func setScreenLocked(_ locked: Bool) {
        let unlocked = isScreenLocked && !locked
        isScreenLocked = locked
        if unlocked { resetReminderSession() }
    }

    @discardableResult
    func joinFromMenu(_ meeting: CalendarMeeting, record: Bool, local: Bool? = nil) async -> String? {
        if !hasFreshSnapshot {
            await refresh()
        }
        guard hasFreshSnapshot else {
            return String(localized: "Calendar access could not be refreshed. Open Calendar settings and try again.")
        }
        guard join(meeting, record: meeting.meetingURL == nil || record, local: local) else {
            return String(localized: "This meeting changed or is no longer available. Reopen the Diduny menu and select it again.")
        }
        return nil
    }

    func start() {
        guard polling == nil else { return }
        polling = Task { [weak self] in
            while !Task.isCancelled {
                if let self { await self.tick() }
                do { try await Task.sleep(for: .seconds(15)) } catch { return }
            }
        }
    }

    /// One 15 s step: reads when due (60 s near a meeting, else 240 s), a fallback block pass,
    /// reminders and the tick hook.
    func tick() async {
        let now = clock()
        menuClock = now
        let interval = CalendarRefreshPolicy.readInterval(meetings, now: now, reminderMinutes: configuration.reminderMinutes)
        let changed = CalendarRefreshPolicy.readDue(fetchedAt: fetchedAt, now: now, interval: interval) ? await refresh() : false
        // Every tick: the browser read has its own one-minute gate.
        refreshBrowserCalendar?()
        // A changed read already started a pass; no second one in the same tick.
        if !changed, CalendarRefreshPolicy.blockPassDue(lastPass: lastBlockPassAt, lastPassFailed: lastBlockPassFailed, now: clock()) {
            await syncBlocksNow()
        }
        deliverReminders()
        onTick?()
    }

    func stop() {
        polling?.cancel(); polling = nil; generation = UUID(); busy = false; lastSnapshot = nil
        storeChangeTask?.cancel(); storeChangeTask = nil
        refreshAgain = false; refreshAgainForced = false
    }

    private func deliverReminders() {
        guard !isScreenLocked else { return }
        let now = clock()
        let early = onEarlyReminder == nil ? [] : configuration.ledger.dueEarly(
            meetings, selected: configuration.selected, now: now, fetchedAt: fetchedAt,
            leadMinutes: configuration.reminderMinutes)
        let due = onReminder == nil || configuration.reminderStyle == .off ? [] : configuration.ledger.due(
            meetings, selected: configuration.selected, now: now, fetchedAt: fetchedAt,
            leadMinutes: 0, repeatDuringMeeting: configuration.repeatDuringMeeting)
        guard !early.isEmpty || !due.isEmpty else { return }
        persist()
        // The start reminder replaces a heads-up that is still on screen.
        if !due.isEmpty { onReminder?(due) } else { onEarlyReminder?(early) }
    }
    // MARK: - Accounts and Busy blocks

    var accounts: [CalendarAccount] {
        CalendarAccount.accounts(from: calendars, defaultCalendarID: defaultCalendarID, picks: configuration.mainCalendars)
    }

    func accountName(_ account: CalendarAccount) -> String {
        configuration.accountNames[account.id]?.nilIfBlank ?? account.sourceTitle
    }

    func accountName(id: String) -> String {
        accounts.first { $0.id == id }.map(accountName) ?? configuration.accountNames[id] ?? ""
    }

    func blocks(into account: CalendarAccount) -> Bool {
        isShown(account) && account.canBlock && !configuration.noBlockAccounts.contains(account.id)
    }

    /// Shown means at least one of the account's calendars is selected.
    func isShown(_ account: CalendarAccount) -> Bool {
        account.calendars.contains { configuration.selected.contains($0.id) }
    }

    /// Turning an account on shows its main and suggested calendars; off hides all of them.
    func setShown(_ account: CalendarAccount, _ shown: Bool) {
        let ids = shown ? Set(account.calendars.filter { $0.suggested || $0.id == account.mainCalendarID }.map(\.id))
            : Set(account.calendars.map(\.id))
        if shown { configuration.selected.formUnion(ids) } else { configuration.selected.subtract(ids) }
        meetings.removeAll { !configuration.selected.contains($0.calendarID) }
        persist()
        Task { await refresh() }
    }

    func renameAccount(_ id: String, to name: String) {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        configuration.accountNames[id] = name.isEmpty ? nil : name
        persist()
    }

    func setMainCalendar(_ calendarID: String, for accountID: String) {
        configuration.mainCalendars[accountID] = calendarID
        persist()
        Task { await syncBlocksNow() }
    }

    func setBlocks(into accountID: String, _ enabled: Bool) {
        if enabled { configuration.noBlockAccounts.remove(accountID) } else { configuration.noBlockAccounts.insert(accountID) }
        persist()
        Task { await syncBlocksNow() }
    }

    /// Shown accounts whose main calendar events can place Busy blocks into other accounts.
    var blockSourceAccounts: [CalendarAccount] {
        accounts.filter { $0.mainCalendarID != nil && isShown($0) }
    }

    /// Accounts allowed to receive Busy blocks.
    var blockTargetAccounts: [CalendarAccount] {
        accounts.filter(blocks(into:))
    }

    /// Accounts that can receive Busy blocks from `accountID`.
    func eligibleBlockTargets(from accountID: String) -> [CalendarAccount] {
        blockTargetAccounts.filter { $0.id != accountID }
    }

    func blocks(from sourceID: String, into targetID: String) -> Bool {
        guard sourceID != targetID, blockTargetAccounts.contains(where: { $0.id == targetID }) else { return false }
        guard let allowed = configuration.blockTargets[sourceID] else { return true }
        return allowed.contains(targetID)
    }

    func activeBlockTargets(from accountID: String) -> [CalendarAccount] {
        eligibleBlockTargets(from: accountID).filter { blocks(from: accountID, into: $0.id) }
    }

    func setBlocks(from sourceID: String, into targetID: String, _ enabled: Bool) {
        let eligible = Set(eligibleBlockTargets(from: sourceID).map(\.id))
        guard eligible.contains(targetID) else { return }
        // Every account that could receive blocks, shown or hidden now, so a hidden account keeps its direction.
        let all = Set(accounts.filter { $0.canBlock && $0.id != sourceID }.map(\.id))
        updateBlocking { config in
            var selected = config.blockTargets[sourceID] ?? all
            if enabled { selected.insert(targetID) } else { selected.remove(targetID) }
            config.blockTargets[sourceID] = selected.isSuperset(of: all) ? nil : selected
        }
    }

    func setAllBlockTargets(from sourceID: String, enabled: Bool) {
        updateBlocking { config in
            config.blockTargets[sourceID] = enabled ? nil : []
        }
    }

    /// Moves legacy per-account "Put Busy blocks here" exclusions into directional `blockTargets` once.
    private func migrateNoBlockAccountsIfNeeded() {
        guard !configuration.noBlockAccounts.isEmpty, !calendars.isEmpty else { return }
        let excluded = configuration.noBlockAccounts
        // Hidden accounts too, so their exclusion is kept when they are shown later.
        let allWritable = accounts.filter(\.canBlock)
        // Every account that can be a source, hidden ones too: a hidden account shown later keeps the exclusion.
        for source in accounts where source.mainCalendarID != nil {
            let eligible = Set(allWritable.filter { $0.id != source.id }.map(\.id))
            let affected = eligible.intersection(excluded)
            guard !affected.isEmpty else { continue }
            var selected = (configuration.blockTargets[source.id] ?? eligible).intersection(eligible)
            selected.subtract(affected)
            configuration.blockTargets[source.id] = selected == eligible ? nil : selected
        }
        configuration.noBlockAccounts = []
        persist()
    }

    /// The main calendar macOS suggests today is saved, so a later change of the default calendar
    /// in Calendar does not move every block to another calendar.
    private func keepMainCalendars() {
        var changed = false
        for account in accounts where configuration.mainCalendars[account.id] == nil {
            guard let main = account.mainCalendarID else { continue }
            configuration.mainCalendars[account.id] = main
            changed = true
        }
        if changed { persist() }
    }

    /// The rules make blocks for this meeting in another account, so a switch for it does something.
    /// Excluded meetings count too, so they can be included again.
    func canBlock(_ meeting: CalendarMeeting, now: Date = Date()) -> Bool {
        guard configuration.blocking, meeting.blockKey != nil, let account = meeting.accountID else { return false }
        let request = blockRequest(now: now)
        guard request.sourceCalendars.contains(meeting.calendarID), meeting.end > now, meeting.start < request.to,
              request.counts(allDay: meeting.allDay, free: meeting.free ?? false,
                             canceled: meeting.cancelled, declined: meeting.declined) else { return false }
        return request.targets.contains { $0.accountID != account && (request.allowedTargets[account]?.contains($0.accountID) ?? true) }
    }

    func isBlocked(_ meeting: CalendarMeeting) -> Bool {
        meeting.blockKey.map { !configuration.noBlockEvents.contains($0) } ?? false
    }

    func setBlocked(_ meeting: CalendarMeeting, _ enabled: Bool) {
        guard let key = meeting.blockKey else { return }
        if enabled { configuration.noBlockEvents.remove(key) } else { configuration.noBlockEvents.insert(key) }
        persist()
        Task { await syncBlocksNow() }
    }

    /// Accounts other than the meeting's own that hold its block.
    func blockedAccounts(for meeting: CalendarMeeting) -> [String] {
        guard let key = meeting.blockKey else { return [] }
        return (blockedIn[key] ?? []).filter { $0 != meeting.accountID }.sorted()
    }

    /// The one-time offer for people who connected before blocking existed.
    var needsBlockingOffer: Bool { configuration.connected && !configuration.blockingOffered }

    func answerBlockingOffer(enable: Bool) {
        configuration.blockingOffered = true
        persist()
        setBlocking(enable)
    }

    /// Off deletes the blocks, so no calendar stays busy without a reason.
    func setBlocking(_ enabled: Bool) {
        configuration.blocking = enabled
        persist()
        Task {
            if enabled {
                await syncBlocksNow()
            } else {
                // A pass that already runs can still save a block; remove after it ends.
                await waitForBlockSync()
                guard !configuration.blocking else { return }
                do {
                    _ = try await removeBlocks(blockOwner)
                    blockedIn = [:]; blockCount = 0; blockError = nil
                } catch {
                    blockError = error.localizedDescription
                }
            }
        }
    }

    /// Changes a blocking rule and places, moves or removes blocks to match it.
    func updateBlocking(_ update: (inout CalendarConfiguration) -> Void) {
        let note = configuration.blockNote ? configuration.effectiveBlockNote : nil
        update(&configuration)
        if note != (configuration.blockNote ? configuration.effectiveBlockNote : nil) {
            configuration.blockNotePending = true
            blockNoteRevision += 1
        }
        persist()
        Task { await syncBlocksNow() }
    }

    /// Deletes blocks that stayed while blocking is off: from another Mac, or after a failed removal.
    /// Nil when the calendar refused.
    func removeLeftoverBlocks() async -> Int? {
        guard !configuration.blocking else { return nil }
        do {
            let removed = try await removeBlocks(nil)
            blockError = nil
            if !configuration.blocking { blockedIn = [:]; blockCount = 0 }
            return removed
        } catch {
            blockError = error.localizedDescription
            return nil
        }
    }

    /// The meetings of the coming weeks and the blocks the current rules place for them. Writes nothing.
    /// `preview` holds future blocks (`now...to`) for the Add Blocks count; `example` starts at midnight
    /// today so the example day shows the whole day rather than only hours after now.
    func blockPreview(now: Date = Date()) async -> (meetings: [CalendarMeeting], preview: CalendarBlocking.Preview, example: CalendarBlocking.Preview)? {
        guard configuration.connected, !calendars.isEmpty else { return nil }
        let request = blockRequest(now: now)
        let dayStart = Calendar.current.startOfDay(for: request.from)
        // The same calendars the sync pass reads, so the confirmed count matches what it writes.
        let scope = Set(calendars.filter { !$0.subscription && !$0.birthday }.map(\.id))
        guard let all = try? await readRange(scope, dayStart, request.to) else { return nil }
        let futureMeetings = all.filter { $0.end > request.from }
        let shown = all.filter { configuration.selected.contains($0.calendarID) || request.sourceCalendars.contains($0.calendarID) }
        return (
            shown,
            CalendarBlocking.preview(meetings: futureMeetings, request: request),
            CalendarBlocking.preview(meetings: all, request: request)
        )
    }

    private func blockRequest(now: Date = Date()) -> CalendarBlockRequest {
        let targets = accounts.filter(blocks(into:)).compactMap { account in
            account.mainCalendarID.map { CalendarBlocking.Target(accountID: account.id, calendarID: $0) }
        }
        // Only main calendars make an account busy for others; a colleague's shared calendar does not.
        let sources = Set(accounts.filter(isShown).compactMap(\.mainCalendarID))
        return CalendarBlockRequest(sourceCalendars: sources, targets: targets,
                                    allowedTargets: configuration.blockTargets,
                                    excluded: configuration.noBlockEvents, from: now,
                                    to: now.addingTimeInterval(TimeInterval(configuration.blockWeeks * 7 * 86400)),
                                    note: configuration.blockNote, noteText: configuration.effectiveBlockNote,
                                    rewriteNotes: configuration.blockNotePending, owner: blockOwner,
                                    skipFree: configuration.skipFree,
                                    skipAllDay: configuration.skipAllDay, skipDeclined: configuration.skipDeclined)
    }

    private func waitForBlockSync() async {
        while blockSyncing { try? await Task.sleep(for: .milliseconds(50)) }
    }

    /// One pass at a time; a request during a pass runs one more pass after it.
    func syncBlocksNow() async {
        guard configuration.connected, configuration.blocking, !calendars.isEmpty else { return }
        guard !blockSyncing else { blockSyncAgain = true; return }
        blockSyncing = true
        defer { blockSyncing = false }
        repeat {
            blockSyncAgain = false
            do {
                let request = blockRequest(now: clock())
                let revision = blockNoteRevision
                let result = try await syncBlocks(request)
                if request.rewriteNotes, result.failures == 0, revision == blockNoteRevision {
                    configuration.blockNotePending = false; persist()
                }
                lastBlockPassAt = clock(); lastBlockPassFailed = result.failures > 0
                Log.app.info("[CalendarBlocks] pass failures=\(result.failures, privacy: .public) blocks=\(result.count, privacy: .public)")
                if blockLoopGuard.record(applied: result.applied, at: clock()) {
                    Log.app.notice("[CalendarBlocks] loop guard: store-triggered passes paused 30 min")
                }
                guard configuration.blocking, configuration.connected else { return }
                // The pass wrote something, or the placed blocks differ (another Mac, a removal by hand):
                // views that show blocks reload.
                if result.applied > 0 || result.count != blockCount || result.blockedIn != blockedIn { changeRevision += 1 }
                blockedIn = result.blockedIn
                blockCount = result.count
                blockError = result.failures > 0
                    ? String(localized: "Some Busy blocks could not be saved. Diduny will try again in a minute.") : nil
            } catch {
                lastBlockPassAt = clock(); lastBlockPassFailed = true
                blockError = error.localizedDescription
            }
        } while blockSyncAgain && configuration.blocking && configuration.connected
    }

    private func persist() {
        if let data = try? JSONEncoder().encode(configuration) { defaults.set(data, forKey: Self.key) }
    }
}
