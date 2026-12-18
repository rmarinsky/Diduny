@testable import Diduny
import CoreGraphics
import Foundation
import Testing

/// SET-2: the guide's tracking step. 40 ms while Settings moves, 250 ms while it stands still, 1 s while it
/// is minimized, a pause while another app is frontmost, limits of 3 s and 0.2 s, and (P-04-4 on) 10 min and 30 min.
struct PermissionGuideTrackingTests {
    private typealias Controller = PermissionNavigatorController
    private let t0 = Date(timeIntervalSince1970: 1_000_000)
    private let frame = CGRect(x: 100, y: 100, width: 800, height: 600)

    private func tick(_ state: inout Controller.GuideTrackingState, frame: CGRect?, running: Bool, at seconds: TimeInterval,
                      allowed: Bool = true, closesByItself: Bool = true) -> Controller.GuideTick
    {
        Controller.nextTick(state: &state, frame: frame, settingsRunning: running, panelVisible: true,
                            allowedAppFrontmost: allowed, now: t0.addingTimeInterval(seconds), closesByItself: closesByItself)
    }

    /// P-04-4 waits for the owner: by default the guide stays open while Settings runs, as before SET-2.
    @Test func byDefaultTheGuideDoesNotCloseByItself() {
        #expect(Controller.guideClosesByItself == false)
        var state = Controller.GuideTrackingState()
        _ = Controller.nextTick(state: &state, frame: frame, settingsRunning: true, panelVisible: true,
                                allowedAppFrontmost: true, now: t0)
        let hidden = Controller.nextTick(state: &state, frame: nil, settingsRunning: true, panelVisible: true,
                                         allowedAppFrontmost: true, now: t0.addingTimeInterval(601.01))
        #expect(hidden == .keepPolling(after: .seconds(1)))
        let late = Controller.nextTick(state: &state, frame: frame, settingsRunning: true, panelVisible: true,
                                       allowedAppFrontmost: true, now: t0.addingTimeInterval(7200))
        #expect(late == .keepPolling(after: .milliseconds(250)))
    }

    @Test func aMovingSettingsWindowIsFollowedEvery40msAndAStillOneEvery250ms() {
        var state = Controller.GuideTrackingState()
        #expect(tick(&state, frame: frame, running: true, at: 0) == .keepPolling(after: .milliseconds(40)))
        #expect(tick(&state, frame: frame.offsetBy(dx: 10, dy: 0), running: true, at: 0.04) == .keepPolling(after: .milliseconds(40)))
        #expect(tick(&state, frame: frame.offsetBy(dx: 10, dy: 0), running: true, at: 0.9) == .keepPolling(after: .milliseconds(40)))
        #expect(tick(&state, frame: frame.offsetBy(dx: 10, dy: 0), running: true, at: 1.1) == .keepPolling(after: .milliseconds(250)))
        #expect(tick(&state, frame: frame, running: true, at: 5) == .keepPolling(after: .milliseconds(40)), "moved again")
        #expect(state.everFoundSettings)
    }

    @Test func minimizedSettingsIsCheckedOnceASecondAndGivenUpAfterTenMinutes() {
        var state = Controller.GuideTrackingState()
        _ = tick(&state, frame: frame, running: true, at: 0)
        #expect(tick(&state, frame: nil, running: true, at: 1) == .keepPolling(after: .seconds(1)))
        #expect(tick(&state, frame: nil, running: true, at: 600) == .keepPolling(after: .seconds(1)))
        #expect(tick(&state, frame: nil, running: true, at: 601.01) == .dismiss)
    }

    @Test func anotherAppInFrontPausesTheLoop() {
        var state = Controller.GuideTrackingState()
        _ = tick(&state, frame: frame, running: true, at: 0)
        #expect(tick(&state, frame: frame, running: true, at: 2, allowed: false) == .waitForActivation)
        #expect(tick(&state, frame: frame, running: true, at: 3) == .keepPolling(after: .milliseconds(250)))
    }

    @Test func theGuideClosesAfterThirtyMinutes() {
        var state = Controller.GuideTrackingState()
        _ = tick(&state, frame: frame, running: true, at: 0)
        #expect(tick(&state, frame: frame, running: true, at: 1799) == .keepPolling(after: .milliseconds(250)))
        #expect(tick(&state, frame: frame, running: true, at: 1800.01) == .dismiss)
    }

    @Test func settingsThatNeverAppearsClosesTheGuideAfterThreeSeconds() {
        var state = Controller.GuideTrackingState()
        #expect(tick(&state, frame: nil, running: false, at: 0) == .keepPolling(after: .milliseconds(40)))
        #expect(tick(&state, frame: nil, running: false, at: 2.96) == .keepPolling(after: .milliseconds(40)))
        #expect(tick(&state, frame: nil, running: false, at: 3.01) == .dismiss)
    }

    @Test func quittingSettingsClosesTheGuideAfterAFifthOfASecond() {
        var state = Controller.GuideTrackingState()
        _ = tick(&state, frame: frame, running: true, at: 0)
        #expect(tick(&state, frame: nil, running: false, at: 1) == .keepPolling(after: .milliseconds(40)))
        #expect(tick(&state, frame: nil, running: false, at: 1.16) == .keepPolling(after: .milliseconds(40)))
        #expect(tick(&state, frame: nil, running: false, at: 1.21) == .dismiss)
    }
}
