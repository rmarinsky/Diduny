@testable import Diduny
import XCTest

@MainActor
final class MeetingJoinMonitorTests: XCTestCase {
    func test_stableNativeSignalEmitsOneJoinedEvent() {
        let monitor = MeetingJoinMonitor()
        let joinedZoom = MeetingSignal(
            client: .zoom,
            source: .native,
            isInputActive: true,
            isOutputActive: true,
            hasCallWindow: false,
            isFrontmostCallWindow: false
        )
        let startedAt = Date(timeIntervalSince1970: 1000)

        XCTAssertNil(monitor.ingest([joinedZoom], at: startedAt))
        guard case let .joined(meeting) = monitor.ingest([joinedZoom], at: startedAt.addingTimeInterval(1)) else {
            return XCTFail("Expected a joined event after a stable signal")
        }

        XCTAssertEqual(meeting.client, .zoom)
        XCTAssertNil(monitor.ingest([joinedZoom], at: startedAt.addingTimeInterval(2)))
    }

    func test_sessionEndsAfterThirtySecondsWithoutSignal_andNextMeetingCanJoin() {
        let monitor = MeetingJoinMonitor()
        let joinedTeams = MeetingSignal(
            client: .teams,
            source: .native,
            isInputActive: true,
            isOutputActive: true,
            hasCallWindow: false,
            isFrontmostCallWindow: false
        )
        let startedAt = Date(timeIntervalSince1970: 2000)

        XCTAssertNil(monitor.ingest([joinedTeams], at: startedAt))
        guard case let .joined(firstMeeting) = monitor.ingest(
            [joinedTeams],
            at: startedAt.addingTimeInterval(1)
        ) else {
            return XCTFail("Expected the first meeting to join")
        }
        XCTAssertNil(monitor.ingest([], at: startedAt.addingTimeInterval(2)))

        XCTAssertEqual(
            monitor.ingest([], at: startedAt.addingTimeInterval(31)),
            .ended(firstMeeting)
        )

        XCTAssertNil(monitor.ingest([joinedTeams], at: startedAt.addingTimeInterval(32)))
        guard case let .joined(secondMeeting) = monitor.ingest(
            [joinedTeams],
            at: startedAt.addingTimeInterval(33)
        ) else {
            return XCTFail("Expected a later meeting to join")
        }
        XCTAssertNotEqual(firstMeeting.id, secondMeeting.id)
    }

    func test_callIsActiveFromJoinUntilEnd() {
        let monitor = MeetingJoinMonitor()
        let meet = MeetingSignal(client: .googleMeet, source: .browser, isInputActive: true, isOutputActive: true,
                                 hasCallWindow: true, isFrontmostCallWindow: true)
        let startedAt = Date(timeIntervalSince1970: 3000)
        XCTAssertFalse(monitor.isCallActive)
        _ = monitor.ingest([meet], at: startedAt)
        XCTAssertFalse(monitor.isCallActive, "A candidate is not a call yet")
        _ = monitor.ingest([meet], at: startedAt.addingTimeInterval(1))
        XCTAssertTrue(monitor.isCallActive)
        _ = monitor.ingest([], at: startedAt.addingTimeInterval(10))
        XCTAssertTrue(monitor.isCallActive, "A short drop is still the same call")
        _ = monitor.ingest([], at: startedAt.addingTimeInterval(31))
        XCTAssertFalse(monitor.isCallActive)
    }

    func test_differentClientDoesNotKeepPromptedSessionAlive() {
        let monitor = MeetingJoinMonitor()
        let zoom = MeetingSignal(
            client: .zoom,
            source: .native,
            isInputActive: true,
            isOutputActive: true,
            hasCallWindow: false,
            isFrontmostCallWindow: false
        )
        let teams = MeetingSignal(
            client: .teams,
            source: .native,
            isInputActive: true,
            isOutputActive: true,
            hasCallWindow: false,
            isFrontmostCallWindow: false
        )
        let startedAt = Date(timeIntervalSince1970: 2000)

        XCTAssertNil(monitor.ingest([zoom], at: startedAt))
        guard case let .joined(zoomMeeting) = monitor.ingest(
            [zoom],
            at: startedAt.addingTimeInterval(1)
        ) else {
            return XCTFail("Expected Zoom to join")
        }

        XCTAssertNil(monitor.ingest([teams], at: startedAt.addingTimeInterval(2)))
        XCTAssertEqual(
            monitor.ingest([teams], at: startedAt.addingTimeInterval(31)),
            .ended(zoomMeeting)
        )
        XCTAssertNil(monitor.ingest([teams], at: startedAt.addingTimeInterval(32)))
        guard case let .joined(teamsMeeting) = monitor.ingest(
            [teams],
            at: startedAt.addingTimeInterval(33)
        ) else {
            return XCTFail("Expected Teams to join after Zoom ended")
        }
        XCTAssertEqual(teamsMeeting.client, .teams)
    }

    func test_multipleCandidatesPreferFrontmostCallWindow() {
        let monitor = MeetingJoinMonitor()
        let backgroundDuplex = MeetingSignal(
            client: .slackHuddle,
            source: .native,
            isInputActive: true,
            isOutputActive: true,
            hasCallWindow: true,
            isFrontmostCallWindow: false
        )
        let frontmostCall = MeetingSignal(
            client: .webex,
            source: .native,
            isInputActive: false,
            isOutputActive: true,
            hasCallWindow: true,
            isFrontmostCallWindow: true
        )
        let startedAt = Date(timeIntervalSince1970: 3000)
        let signals = [backgroundDuplex, frontmostCall]

        XCTAssertNil(monitor.ingest(signals, at: startedAt))
        guard case let .joined(meeting) = monitor.ingest(signals, at: startedAt.addingTimeInterval(1)) else {
            return XCTFail("Expected the preferred meeting to join")
        }

        XCTAssertEqual(meeting.client, .webex)
    }

    func test_frontmostCallWindowUsesWindowOrderWithinOneApplication() {
        XCTAssertEqual(
            MeetingJoinMonitor.frontmostCallWindowID(
                callWindowIDs: [22, 11],
                orderedWindowIDs: [90, 11, 22]
            ),
            11
        )
    }

    func test_disabledMonitorDoesNotPollOrEmitEvents() async {
        let key = "meetingSuggestionsEnabled"
        let storedValue = UserDefaults.standard.object(forKey: key)
        defer {
            if let storedValue {
                UserDefaults.standard.set(storedValue, forKey: key)
            } else {
                UserDefaults.standard.removeObject(forKey: key)
            }
        }
        SettingsStorage.shared.meetingSuggestionsEnabled = false
        var pollCount = 0
        var events: [MeetingPresenceEvent] = []
        let monitor = MeetingJoinMonitor(
            snapshot: {
                pollCount += 1
                return []
            },
            now: Date.init,
            sleep: { _ in },
            activity: FakeActivitySource()
        )

        monitor.start { events.append($0) }
        await Task.yield()
        monitor.stop()

        XCTAssertEqual(pollCount, 0)
        XCTAssertTrue(events.isEmpty)
    }

    func test_startedMonitorUsesInjectedClockAndSleepToEmitOneJoin() async {
        let key = "meetingSuggestionsEnabled"
        let storedValue = UserDefaults.standard.object(forKey: key)
        defer {
            if let storedValue {
                UserDefaults.standard.set(storedValue, forKey: key)
            } else {
                UserDefaults.standard.removeObject(forKey: key)
            }
        }
        SettingsStorage.shared.meetingSuggestionsEnabled = true
        let startedAt = Date(timeIntervalSince1970: 5000)
        var tick = 0
        var pollCount = 0
        var events: [MeetingPresenceEvent] = []
        let signal = MeetingSignal(
            client: .zoom,
            source: .native,
            isInputActive: true,
            isOutputActive: true,
            hasCallWindow: false,
            isFrontmostCallWindow: false
        )
        let monitor = MeetingJoinMonitor(
            snapshot: {
                pollCount += 1
                return [signal]
            },
            now: { startedAt.addingTimeInterval(TimeInterval(tick)) },
            sleep: { _ in
                tick += 1
                if tick == 2 { throw CancellationError() }
            },
            activity: FakeActivitySource()
        )

        monitor.start { events.append($0) }
        for _ in 0 ..< 20 where events.isEmpty {
            await Task.yield()
        }
        monitor.stop()

        XCTAssertEqual(pollCount, 2)
        XCTAssertEqual(events.count, 1)
        guard case .joined = events.first else {
            return XCTFail("Expected one joined event")
        }
    }

    func test_restartIgnoresSnapshotStartedBeforeStop() async {
        let key = "meetingSuggestionsEnabled"
        let storedValue = UserDefaults.standard.object(forKey: key)
        defer {
            if let storedValue {
                UserDefaults.standard.set(storedValue, forKey: key)
            } else {
                UserDefaults.standard.removeObject(forKey: key)
            }
        }
        SettingsStorage.shared.meetingSuggestionsEnabled = true
        let signal = MeetingSignal(
            client: .zoom,
            source: .native,
            isInputActive: true,
            isOutputActive: true,
            hasCallWindow: false,
            isFrontmostCallWindow: false
        )
        let startedAt = Date(timeIntervalSince1970: 7000)
        var staleContinuation: CheckedContinuation<[MeetingSignal], Never>?
        var staleSnapshotReturned = false
        var snapshotCount = 0
        var clockTick = 0
        var events: [MeetingPresenceEvent] = []
        let monitor = MeetingJoinMonitor(
            snapshot: {
                snapshotCount += 1
                if snapshotCount == 1 {
                    let result = await withCheckedContinuation { continuation in
                        staleContinuation = continuation
                    }
                    staleSnapshotReturned = true
                    return result
                }
                return [signal]
            },
            now: {
                defer { clockTick += 1 }
                return startedAt.addingTimeInterval(TimeInterval(clockTick))
            },
            sleep: { _ in throw CancellationError() },
            activity: FakeActivitySource()
        )

        monitor.start { events.append($0) }
        for _ in 0 ..< 200 where staleContinuation == nil {
            await Task.yield()
        }
        XCTAssertNotNil(staleContinuation, "Stale snapshot never started")
        monitor.stop()

        monitor.start { events.append($0) }
        for _ in 0 ..< 200 where clockTick == 0 {
            await Task.yield()
        }
        XCTAssertNotEqual(clockTick, 0, "Restarted monitor never read the clock")
        staleContinuation?.resume(returning: [signal])
        staleContinuation = nil
        for _ in 0 ..< 200 where !staleSnapshotReturned {
            await Task.yield()
        }
        XCTAssertTrue(staleSnapshotReturned, "Stale snapshot never returned")
        for _ in 0 ..< 5 {
            await Task.yield()
        }
        monitor.stop()

        XCTAssertTrue(events.isEmpty)
    }

    func test_browserRequiresMeetingWindowAndAudioActivity() {
        let chromeAudio = MeetingAudioProcessSnapshot(
            bundleIdentifier: BrowserKind.chrome.bundleIdentifier,
            isInputActive: true,
            isOutputActive: true
        )
        let meetWindow = MeetingWindowSnapshot(
            bundleIdentifier: BrowserKind.chrome.bundleIdentifier,
            title: "Weekly sync - Google Meet",
            isFrontmost: true
        )

        XCTAssertTrue(MeetingJoinMonitor.signals(audio: [chromeAudio], windows: []).isEmpty)
        XCTAssertTrue(MeetingJoinMonitor.signals(audio: [], windows: [meetWindow]).isEmpty)

        XCTAssertEqual(
            MeetingJoinMonitor.signals(audio: [chromeAudio], windows: [meetWindow]),
            [
                MeetingSignal(
                    client: .googleMeet,
                    source: .browser,
                    isInputActive: true,
                    isOutputActive: true,
                    hasCallWindow: true,
                    isFrontmostCallWindow: true
                )
            ]
        )
    }

    func test_nativeBundleProfilesMapDuplexAudioToExpectedClients() {
        let profiles: [(String, MeetingClient)] = [
            ("us.zoom.xos", .zoom),
            ("com.microsoft.teams2", .teams),
            ("com.microsoft.teams", .teams),
            ("Cisco-Systems.Spark", .webex),
            ("com.cisco.webexmeetingsapp", .webex),
            ("com.tinyspeck.slackmacgap", .slackHuddle),
            ("com.apple.FaceTime", .faceTime)
        ]

        for (bundleIdentifier, client) in profiles {
            let signals = MeetingJoinMonitor.signals(
                audio: [
                    MeetingAudioProcessSnapshot(
                        bundleIdentifier: bundleIdentifier,
                        isInputActive: true,
                        isOutputActive: true
                    )
                ],
                windows: []
            )

            XCTAssertEqual(signals.map(\.client), [client], bundleIdentifier)
        }
    }

    func test_nativeChatNotificationAndVoiceMessageAreNotMeetings() {
        let nonMeetingSnapshots: [([MeetingAudioProcessSnapshot], [MeetingWindowSnapshot])] = [
            (
                [MeetingAudioProcessSnapshot(
                    bundleIdentifier: "com.microsoft.teams2",
                    isInputActive: false,
                    isOutputActive: true
                )],
                [MeetingWindowSnapshot(
                    bundleIdentifier: "com.microsoft.teams2",
                    title: "Microsoft Teams",
                    isFrontmost: true
                )]
            ),
            (
                [MeetingAudioProcessSnapshot(
                    bundleIdentifier: "com.tinyspeck.slackmacgap",
                    isInputActive: true,
                    isOutputActive: false
                )],
                [MeetingWindowSnapshot(
                    bundleIdentifier: "com.tinyspeck.slackmacgap",
                    title: "Slack",
                    isFrontmost: true
                )]
            ),
            (
                [],
                [MeetingWindowSnapshot(
                    bundleIdentifier: "com.microsoft.teams2",
                    title: "Teams Meeting",
                    isFrontmost: true
                )]
            )
        ]

        for (audio, windows) in nonMeetingSnapshots {
            XCTAssertTrue(MeetingJoinMonitor.signals(audio: audio, windows: windows).isEmpty)
        }
    }

    func test_shortSignalFlapDoesNotJoin() {
        let monitor = MeetingJoinMonitor()
        let signal = MeetingSignal(
            client: .faceTime,
            source: .native,
            isInputActive: true,
            isOutputActive: true,
            hasCallWindow: false,
            isFrontmostCallWindow: false
        )
        let startedAt = Date(timeIntervalSince1970: 4000)

        XCTAssertNil(monitor.ingest([signal], at: startedAt))
        XCTAssertNil(monitor.ingest([], at: startedAt.addingTimeInterval(1)))
        XCTAssertNil(monitor.ingest([signal], at: startedAt.addingTimeInterval(2)))
    }

    func test_stableBrowserSignalEmitsOneJoinedEvent() {
        let monitor = MeetingJoinMonitor()
        let meet = MeetingSignal(
            client: .googleMeet,
            source: .browser,
            isInputActive: true,
            isOutputActive: false,
            hasCallWindow: true,
            isFrontmostCallWindow: true
        )
        let startedAt = Date(timeIntervalSince1970: 6000)

        XCTAssertNil(monitor.ingest([meet], at: startedAt))
        guard case let .joined(meeting) = monitor.ingest([meet], at: startedAt.addingTimeInterval(1)) else {
            return XCTFail("Expected a browser meeting to join")
        }
        XCTAssertEqual(meeting.client, .googleMeet)
        XCTAssertNil(monitor.ingest([meet], at: startedAt.addingTimeInterval(2)))
    }

    func test_meetingClientMappingUsesEverySupportedBrowserFamily() {
        let meetings: [(title: String, client: MeetingClient)] = [
            ("Product review - Google Meet", .googleMeet),
            ("Zoom Meeting", .zoom),
            ("Microsoft Teams Meeting", .teams),
            ("Webex Personal Room", .webex)
        ]

        for browser in BrowserKind.allCases {
            let audioBundleIdentifier = browser == .safari
                ? "com.apple.WebKit.WebContent"
                : browser.bundleIdentifier + ".helper"
            for meeting in meetings {
                let signals = MeetingJoinMonitor.signals(
                    audio: [
                        MeetingAudioProcessSnapshot(
                            bundleIdentifier: audioBundleIdentifier,
                            isInputActive: true,
                            isOutputActive: false
                        )
                    ],
                    windows: [
                        MeetingWindowSnapshot(
                            bundleIdentifier: browser.bundleIdentifier,
                            title: meeting.title,
                            isFrontmost: false
                        )
                    ]
                )

                XCTAssertEqual(signals.map(\.client), [meeting.client], "\(browser.rawValue): \(meeting.title)")
            }
        }
    }

    func test_systemWithoutProcessSelectorsRequiresCallWindowAndActiveSystemInput() {
        let zoomWindow = MeetingWindowSnapshot(
            bundleIdentifier: "us.zoom.xos",
            title: "Zoom Meeting",
            isFrontmost: false
        )

        XCTAssertTrue(
            MeetingJoinMonitor.signals(
                audio: [],
                windows: [zoomWindow],
                supportsProcessActivity: false,
                systemInputActive: false
            ).isEmpty
        )
        XCTAssertEqual(
            MeetingJoinMonitor.signals(
                audio: [],
                windows: [zoomWindow],
                supportsProcessActivity: false,
                systemInputActive: true
            ).map(\.client),
            [.zoom]
        )
    }

    // MARK: - IDLE-1 / IDLE-2 safety (pass on the 1 s poll)

    /// Runs a started monitor on a fake clock: every injected sleep advances one fake second.
    private func runStarted(
        seconds: Int,
        signals: @escaping (Int) -> [MeetingSignal]
    ) async -> (monitor: MeetingJoinMonitor, events: [(tick: Int, event: MeetingPresenceEvent)]) {
        let startedAt = Date(timeIntervalSince1970: 7000)
        var tick = 0
        var events: [(tick: Int, event: MeetingPresenceEvent)] = []
        let monitor = MeetingJoinMonitor(
            snapshot: { signals(tick) },
            now: { startedAt.addingTimeInterval(TimeInterval(tick)) },
            sleep: { seconds in
                tick += Int(seconds.rounded(.up))
                if tick >= 1000 { throw CancellationError() }
            },
            activity: FakeActivitySource()
        )
        monitor.start { events.append((tick, $0)) }
        for _ in 0 ..< 20000 where tick < seconds {
            await Task.yield()
        }
        return (monitor, events)
    }

    private func withSuggestionsOn(_ body: () async -> Void) async {
        let key = "meetingSuggestionsEnabled"
        let storedValue = UserDefaults.standard.object(forKey: key)
        defer {
            if let storedValue {
                UserDefaults.standard.set(storedValue, forKey: key)
            } else {
                UserDefaults.standard.removeObject(forKey: key)
            }
        }
        SettingsStorage.shared.meetingSuggestionsEnabled = true
        await body()
    }

    private var zoomSignal: MeetingSignal {
        MeetingSignal(client: .zoom, source: .native, isInputActive: true, isOutputActive: true,
                      hasCallWindow: false, isFrontmostCallWindow: false)
    }

    func test_promptedSessionStaysAliveWhileScansSeeTheCall() async {
        await withSuggestionsOn {
            let signal = zoomSignal
            let run = await runStarted(seconds: 40) { _ in [signal] }
            defer { run.monitor.stop() }
            let joined = run.events.filter { if case .joined = $0.event { return true }; return false }
            let ended = run.events.filter { if case .ended = $0.event { return true }; return false }
            XCTAssertEqual(joined.count, 1)
            XCTAssertEqual(ended.count, 0)
            XCTAssertTrue(run.monitor.isCallActive)
        }
    }

    func test_endedFiresThirtySecondsAfterLastValidScan() async {
        await withSuggestionsOn {
            let signal = zoomSignal
            let run = await runStarted(seconds: 45) { tick in tick <= 10 ? [signal] : [] }
            defer { run.monitor.stop() }
            let ended = run.events.filter { if case .ended = $0.event { return true }; return false }
            XCTAssertEqual(ended.count, 1)
            XCTAssertEqual(ended.first?.tick, 40, "ended comes at the first scan 30 s after the last valid one")
        }
    }

    func test_windowsAreReadOnlyWhenASupportedAppHasAudio() async {
        var windowReads = 0
        let readWindows: () async -> [MeetingWindowSnapshot] = {
            windowReads += 1
            return []
        }
        func scan(_ processes: [MeetingAudioProcessSnapshot], supports: Bool = true, input: Bool = false)
            -> MeetingJoinMonitor.CoreAudioScan
        {
            MeetingJoinMonitor.CoreAudioScan(processes: processes, supportsProcessActivity: supports, systemInputActive: input)
        }

        let spotify = MeetingAudioProcessSnapshot(bundleIdentifier: "com.spotify.client", isInputActive: false, isOutputActive: true)
        _ = await MeetingJoinMonitor.captureSignals(readAudio: { scan([spotify]) }, readWindows: readWindows)
        XCTAssertEqual(windowReads, 0)

        let chrome = MeetingAudioProcessSnapshot(bundleIdentifier: "com.google.Chrome", isInputActive: false, isOutputActive: true)
        _ = await MeetingJoinMonitor.captureSignals(readAudio: { scan([chrome]) }, readWindows: readWindows)
        XCTAssertEqual(windowReads, 1)

        _ = await MeetingJoinMonitor.captureSignals(readAudio: { scan([], supports: false, input: false) }, readWindows: readWindows)
        XCTAssertEqual(windowReads, 1)
    }
}

extension MeetingJoinMonitorTests {
    // MARK: - IDLE-1 / IDLE-2: events instead of a 1 s poll

    /// A started monitor on a fake clock, with the fake activity source. Each injected sleep advances
    /// the clock by its length; `pause` makes the loop wait (it never resumes by itself).
    private final class Clock {
        var now: TimeInterval = 0
        var sleeps: [TimeInterval] = []
    }

    func test_noEventsMeansOneScanPerThirtySecondsWhileIdle() async {
        await withSuggestionsOn {
            let clock = Clock()
            var scans = 0
            let monitor = MeetingJoinMonitor(
                snapshot: { scans += 1; return [] },
                now: { Date(timeIntervalSince1970: 9000 + clock.now) },
                sleep: { seconds in
                    clock.sleeps.append(seconds)
                    clock.now += seconds
                    if clock.now > 60 { throw CancellationError() }
                },
                activity: FakeActivitySource()
            )
            monitor.start { _ in }
            for _ in 0 ..< 200 where clock.now <= 60 { await Task.yield() }
            monitor.stop()
            XCTAssertEqual(scans, 3, "t 0, 30, 60")
            XCTAssertEqual(Set(clock.sleeps), [30])
        }
    }

    func test_activityEventScansImmediatelyAndThenDecidesAtOneSecond() async throws {
        try await withSuggestionsOnThrowing {
            let activity = FakeActivitySource()
            var signal: [MeetingSignal] = []
            var scans = 0
            var now: TimeInterval = 0
            var events: [MeetingPresenceEvent] = []
            var sleeps: [TimeInterval] = []
            let monitor = MeetingJoinMonitor(
                snapshot: { scans += 1; return signal },
                now: { Date(timeIntervalSince1970: 9000 + now) },
                sleep: { seconds in
                    sleeps.append(seconds)
                    if seconds >= 30 {
                        // The safety poll: wait until woken (cancelled).
                        try await Task.sleep(for: .seconds(3600))
                    }
                    now += seconds
                    if now > 105 { throw CancellationError() }
                },
                activity: activity
            )
            defer { monitor.stop() }
            monitor.start { events.append($0) }
            for _ in 0 ..< 50 where scans < 1 { await Task.yield() }
            XCTAssertEqual(scans, 1)
            XCTAssertEqual(activity.startCount, 1)

            signal = [zoomSignal]
            now = 100
            activity.fire()
            for _ in 0 ..< 200 where events.isEmpty { try await Task.sleep(for: .milliseconds(5)) }
            XCTAssertGreaterThanOrEqual(scans, 3, "woken scan (candidate), then a 1 s scan (joined)")
            XCTAssertEqual(sleeps.first, 30)
            XCTAssertTrue(sleeps.dropFirst().contains(1))
            guard case .joined = events.first else { return XCTFail("Expected a join") }
        }
    }

    func test_endedStillFiresThirtySecondsAfterLastValidScan() async {
        await withSuggestionsOn {
            let signal = zoomSignal
            let run = await runStarted(seconds: 45) { tick in tick <= 10 ? [signal] : [] }
            defer { run.monitor.stop() }
            let ended = run.events.filter { if case .ended = $0.event { return true }; return false }
            XCTAssertEqual(ended.first?.tick, 40)
        }
    }

    func test_stopStopsTheActivitySource() async {
        await withSuggestionsOn {
            let activity = FakeActivitySource()
            var scans = 0
            let monitor = MeetingJoinMonitor(
                snapshot: { scans += 1; return [] },
                sleep: { _ in try await Task.sleep(for: .seconds(3600)) },
                activity: activity
            )
            monitor.start { _ in }
            for _ in 0 ..< 50 where scans < 1 { await Task.yield() }
            monitor.stop()
            XCTAssertEqual(activity.stopCount, 1)
            let before = scans
            activity.fire()
            monitor.wake()
            for _ in 0 ..< 20 { await Task.yield() }
            XCTAssertEqual(scans, before)
        }
    }

    func test_disabledMonitorDoesNotStartTheActivitySource() async {
        let key = "meetingSuggestionsEnabled"
        let storedValue = UserDefaults.standard.object(forKey: key)
        defer {
            if let storedValue { UserDefaults.standard.set(storedValue, forKey: key) } else { UserDefaults.standard.removeObject(forKey: key) }
        }
        SettingsStorage.shared.meetingSuggestionsEnabled = false
        let activity = FakeActivitySource()
        let monitor = MeetingJoinMonitor(snapshot: { [] }, sleep: { _ in }, activity: activity)
        monitor.start { _ in }
        monitor.stop()
        XCTAssertEqual(activity.startCount, 0)
    }

    func test_constantBrowserAudioWithoutCallWindowReadsWindowsOnlyOnTriggers() async {
        await withSuggestionsOn {
            let chrome = MeetingAudioProcessSnapshot(bundleIdentifier: "com.google.Chrome", isInputActive: false, isOutputActive: true)
            let audio = MeetingJoinMonitor.CoreAudioScan(processes: [chrome], supportsProcessActivity: true, systemInputActive: false)
            var windowReads = 0
            let clock = Clock()
            let activity = FakeActivitySource()
            let monitor = MeetingJoinMonitor(
                snapshot: {
                    await MeetingJoinMonitor.captureSignals(readAudio: { audio }, readWindows: { windowReads += 1; return [] })
                },
                now: { Date(timeIntervalSince1970: 9000 + clock.now) },
                sleep: { seconds in
                    clock.now += seconds
                    if clock.now > 120 { throw CancellationError() }
                },
                activity: activity
            )
            monitor.start { _ in }
            for _ in 0 ..< 400 where clock.now <= 120 { await Task.yield() }
            monitor.stop()
            XCTAssertLessThanOrEqual(windowReads, 5, "t 0, 30, 60, 90, 120; the 1 s poll read 121 times")
        }
    }

    private func withSuggestionsOnThrowing(_ body: () async throws -> Void) async throws {
        let key = "meetingSuggestionsEnabled"
        let storedValue = UserDefaults.standard.object(forKey: key)
        defer {
            if let storedValue { UserDefaults.standard.set(storedValue, forKey: key) } else { UserDefaults.standard.removeObject(forKey: key) }
        }
        SettingsStorage.shared.meetingSuggestionsEnabled = true
        try await body()
    }
}

/// Stands in for the CoreAudio listeners: `fire()` is an audio change.
@MainActor
final class FakeActivitySource: MeetingAudioActivitySource {
    private(set) var startCount = 0
    private(set) var stopCount = 0
    private var onChange: (@MainActor () -> Void)?

    func start(onChange: @escaping @MainActor () -> Void) {
        startCount += 1
        self.onChange = onChange
    }

    func stop() {
        stopCount += 1
        onChange = nil
    }

    func fire() {
        onChange?()
    }
}
