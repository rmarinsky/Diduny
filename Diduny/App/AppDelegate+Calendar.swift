import AppIntents
import AppKit
import EventKit

extension AppDelegate {
    func setupCalendarIntegration() {
        let connection = CalendarConnection.shared
        connection.onReminder = { [weak self, weak connection] meetings in
            guard let self, let connection else { return }
            self.calendarReminderController.show(meetings, connection: connection)
        }
        connection.onEarlyReminder = { [weak self, weak connection] meetings in
            guard let self, let connection else { return }
            self.calendarReminderController.showEarly(meetings, connection: connection)
        }
        connection.onJoin = { [weak self] meeting, record, local in
            self?.joinCalendarMeeting(meeting, record: record, local: local)
        }
        connection.onRefresh = { [weak self] in
            guard let self else { return }
            Task { @MainActor in await self.calendarRecordingLinker.run(storage: .shared, connection: .shared) }
        }
        // A store change may be weeks ahead, outside the 8 days a read compares: the recordings it may
        // match are tried once per burst, also when the read is equal (CAL-2).
        connection.onStoreChange = { [weak self] in
            guard let self else { return }
            Task { @MainActor in await self.calendarRecordingLinker.run(storage: .shared, connection: .shared) }
        }
        connection.onTick = { [weak self] in
            self?.offerStopIfLinkedMeetingEnded()
            self?.runLinkerIfLibraryChanged()
        }
        connection.refreshBrowserCalendar = { BrowserCalendarConnection.shared.read() }
        connection.start()
        BrowserCalendarConnection.shared.onMeetingsChanged = { CalendarConnection.shared.browserMeetingsChanged() }
        // EventKit posts bursts of these for one sync: one read and one Busy block pass after the burst (CAL-2).
        calendarStoreObserver = NotificationCenter.default.addObserver(forName: .EKEventStoreChanged, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated {
                // Recordings of the last 30 days that matched nothing are tried again; older ones once per
                // launch and after a calendar selection change (D-25).
                self?.calendarRecordingLinker.calendarChanged(since: Date().addingTimeInterval(-30 * 86400))
                CalendarConnection.shared.storeChanged()
            }
        }
        calendarWakeObserver = NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.didWakeNotification, object: nil, queue: .main) { _ in
            Task { @MainActor in
                CalendarConnection.shared.resetReminderSession()
                // The Mac may have slept across a day change: one block pass too.
                await CalendarConnection.shared.refresh(force: true)
            }
        }
        // Reminders wait while the screen is locked; a meeting still running is offered after unlock.
        calendarLockObservers = [("com.apple.screenIsLocked", true), ("com.apple.screenIsUnlocked", false)].map { name, locked in
            DistributedNotificationCenter.default().addObserver(forName: Notification.Name(name), object: nil, queue: .main) { _ in
                Task { @MainActor in CalendarConnection.shared.setScreenLocked(locked) }
            }
        }
    }

    /// A finished meeting recording is linked within one tick: the linker runs when the library changed,
    /// not only after a calendar read that changed (CAL-1).
    func runLinkerIfLibraryChanged() {
        let revision = RecordingsLibraryStorage.shared.libraryRevision
        guard revision != linkerLibraryRevision else { return }
        linkerLibraryRevision = revision
        Task { @MainActor in await calendarRecordingLinker.run(storage: .shared, connection: .shared) }
    }

    /// The calendar meeting being recorded has ended: offer to stop instead of recording on silently.
    func offerStopIfLinkedMeetingEnded(now: Date = Date()) {
        guard appState.meetingRecordingState == .recording else { return }
        let recordingID = meetingRecorderService.currentRecordingId
        let stored = recordingID.flatMap { id in RecordingsLibraryStorage.shared.recordings.first(where: { $0.id == id })?.calendarMeeting }
        // A meeting extended or moved in Calendar after linking ends when Calendar now says.
        let linked = stored.map { stored in CalendarConnection.shared.meetings.first(where: { $0.id == stored.id }) ?? stored }
        guard CalendarMeeting.stopPromptDue(meeting: linked, recordingID: recordingID, offered: meetingEndPromptsOffered, now: now,
                                            callActive: meetingJoinMonitor.isCallActive),
              let id = recordingID, let meeting = linked else { return }
        meetingEndPromptsOffered.insert(id)
        let title = CalendarConnection.shared.configuration.hideNames ? String(localized: "Meeting") : meeting.title
        calendarReminderController.showMeetingEnded(title: String(localized: "\(title) has ended"),
                                                    message: String(localized: "Diduny is still recording this meeting.")) { [weak self] in
            self?.stopMeetingRecording(ifCurrent: id)
        }
    }

    /// The call detector saw the call end while a meeting is recorded. Rejoining closes the offer.
    func offerStopAfterCallEnded(_ call: DetectedMeeting) {
        guard appState.meetingRecordingState == .recording, let id = meetingRecorderService.currentRecordingId else { return }
        meetingEndPromptsOffered.insert(id) // The calendar end prompt is not needed after this one.
        calendarReminderController.showMeetingEnded(
            title: String(localized: "Looks like the call ended"),
            message: String(localized: "\(call.client.displayName) stopped. Diduny is still recording. If you rejoin, recording just continues.")
        ) { [weak self] in
            self?.stopMeetingRecording(ifCurrent: id)
        }
    }

    /// Back in a call: the stop offer closes and recording continues.
    func closeStopOfferAfterRejoin() {
        guard calendarReminderController.isShowingMeetingEnded else { return }
        calendarReminderController.closeMeetingEnded()
        if appState.meetingRecordingState == .recording {
            DictationOverlayController.shared.showInfoDuringRecording(
                message: String(localized: "Back in the call — still recording"), mode: .meeting, duration: 3)
        }
    }

    private func stopMeetingRecording(ifCurrent id: UUID) {
        guard appState.meetingRecordingState == .recording, meetingRecorderService.currentRecordingId == id else { return }
        toggleMeetingRecording()
    }

    /// Opens a validated meeting link the way Calendar settings ask: Zoom/Teams app, chosen browser or default browser.
    static func openMeetingLink(_ url: URL, configuration: CalendarConfiguration) -> Bool {
        switch CalendarMeeting.openTarget(for: url, configuration: configuration,
                                          appInstalled: { NSWorkspace.shared.urlForApplication(toOpen: $0) != nil }) {
        case let .app(appLink):
            return NSWorkspace.shared.open(appLink) || NSWorkspace.shared.open(url)
        case let .browser(link, bundleID):
            guard let bundleID, let browser = NSWorkspace.shared.urlForApplication(withBundleIdentifier: bundleID) else {
                return NSWorkspace.shared.open(link)
            }
            NSWorkspace.shared.open([link], withApplicationAt: browser, configuration: NSWorkspace.OpenConfiguration()) { _, error in
                if error != nil { DispatchQueue.main.async { NSWorkspace.shared.open(link) } }
            }
            return true
        }
    }

    /// Settings › Modes › Meeting "From calendar", else Meeting's start (8A), unless the reminder picked one.
    func calendarStartRoute(localOverride: Bool?) -> MeetingStartRoute {
        let modes = SettingsStorage.shared.modeDefaults
        let startsIn = modes.calendarStart.map { meetingStartRoute(segment: $0.segment, override: modes.calendarSelection) }
            ?? meetingStartRoute()
        let segment = RunTimeRouting.calendarSegment(localOverride: localOverride, startsIn: startsIn.segment,
                                                     showsThisMac: RunTimeRouting.calendarShowsThisMac(startsIn))
        return segment == startsIn.segment ? startsIn : meetingStartRoute(segment: segment)
    }

    func joinCalendarMeeting(_ meeting: CalendarMeeting, record: Bool, local: Bool?,
                             openURL: ((URL) -> Bool)? = nil) {
        let openURL = openURL ?? { AppDelegate.openMeetingLink($0, configuration: CalendarConnection.shared.configuration) }
        let opened: Bool
        if let url = meeting.meetingURL {
            guard CalendarMeeting.isJoinURL(url) else { return }
            opened = openURL(url)
        } else {
            guard record else { return }
            opened = true
        }
        let alreadyRecording = appState.meetingRecordingState == .recording
        let busy = appState.meetingRecordingState == .processing ||
            appState.recordingState == .recording || appState.recordingState == .processing ||
            appState.translationRecordingState == .recording || appState.translationRecordingState == .processing ||
            appState.meetingTranslationRecordingState == .recording || appState.meetingTranslationRecordingState == .processing
        switch CalendarJoinDecision.resolve(record: record, openingSucceeded: opened, alreadyRecording: alreadyRecording, busy: busy, isSignedIn: AuthService.shared.isLoggedIn, hasMeetingURL: meeting.meetingURL != nil) {
        case .joinOnly: break
        case let .signInRequired(showAccount):
            if showAccount {
                openSettings(tab: .account)
            } else {
                DictationOverlayController.shared.showInfo(message: String(localized: "The meeting is open. Sign in to Diduny in Account settings before starting a recording."), duration: 5)
            }
        case .openFailed:
            DictationOverlayController.shared.showInfo(message: String(localized: "The meeting link could not be opened. Recording has not started."))
        case .recordingUnavailable:
            DictationOverlayController.shared.showInfo(message: String(localized: "The meeting is open. Finish the current recording task before starting another."))
        case let .linkExisting(showLibrary):
            if let id = meetingRecorderService.currentRecordingId,
               RecordingsLibraryStorage.shared.linkCalendarMeeting(id: id, meeting: meeting) {
                if showLibrary { openMainWindow(section: .recordings) }
            } else {
                DictationOverlayController.shared.showInfo(message: String(localized: "The current recording could not be linked. An existing meeting link was kept."))
            }
        case let .startRecording(showLibrary):
            startMeeting(calendarStartRoute(localOverride: local), calendarMeeting: meeting)
            if showLibrary { openMainWindow(section: .recordings) }
        }
    }
}

// MARK: - Shortcuts actions

struct JoinNextMeetingIntent: AppIntent {
    static let title: LocalizedStringResource = "Join Next Meeting"
    static let description = IntentDescription("Opens the link of the meeting that is running or starts within the next hour.")

    @MainActor func perform() async throws -> some IntentResult & ProvidesDialog {
        let connection = CalendarConnection.shared
        if connection.currentMeetings.isEmpty { await connection.refresh() } // Shortcuts may have just launched Diduny.
        guard let meeting = connection.currentMeetings.first(where: {
            $0.meetingURL != nil && $0.start <= Date().addingTimeInterval(3600)
        }) else {
            return .result(dialog: "No meeting with a link starts within the next hour.")
        }
        if let message = await connection.joinFromMenu(meeting, record: connection.configuration.recordOnJoin) {
            return .result(dialog: "\(message)")
        }
        return .result(dialog: "Joining \(connection.configuration.hideNames ? String(localized: "Meeting") : meeting.title).")
    }
}

struct RecordCurrentMeetingIntent: AppIntent {
    static let title: LocalizedStringResource = "Record Current Meeting"
    static let description = IntentDescription("Starts a meeting recording linked to the calendar meeting that is running now.")

    @MainActor func perform() async throws -> some IntentResult & ProvidesDialog {
        guard let delegate = AppDelegate.current else { return .result(dialog: "Diduny is not ready yet.") }
        let state = delegate.appState.meetingRecordingState
        guard state != .recording, state != .processing else { return .result(dialog: "A meeting recording is already running.") }
        let connection = CalendarConnection.shared
        if let meeting = connection.currentMeetings.first(where: { $0.start <= Date().addingTimeInterval(300) }) {
            delegate.startMeeting(delegate.calendarStartRoute(localOverride: nil), calendarMeeting: meeting)
        } else {
            delegate.toggleMeetingRecording()
        }
        guard Self.started(after: delegate.appState.meetingRecordingState) else {
            return .result(dialog: "Diduny couldn't start the meeting recording. Finish the current recording or sign in, then try again.")
        }
        return .result(dialog: "Diduny is starting the meeting recording.")
    }

    /// A start blocked by sign-in or another recording leaves the state unchanged.
    static func started(after state: RecordingState) -> Bool { state == .processing || state == .recording }
}
