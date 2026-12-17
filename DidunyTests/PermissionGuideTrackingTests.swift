@testable import Diduny
import CoreGraphics
import Foundation
import Testing

/// SET-2 safety net: the guide's tracking step with today's constants.
struct PermissionGuideTrackingTests {
    private typealias Controller = PermissionNavigatorController
    private let t0 = Date(timeIntervalSince1970: 1_000_000)
    private let frame = CGRect(x: 100, y: 100, width: 800, height: 600)

    private func tick(_ state: inout Controller.GuideTrackingState, frame: CGRect?, running: Bool, at seconds: TimeInterval)
        -> Controller.GuideTick
    {
        Controller.nextTick(state: &state, frame: frame, settingsRunning: running, panelVisible: true,
                            allowedAppFrontmost: true, now: t0.addingTimeInterval(seconds))
    }

    @Test func aVisibleSettingsWindowKeepsPollingEvery40ms() {
        var state = Controller.GuideTrackingState()
        #expect(tick(&state, frame: frame, running: true, at: 0) == .keepPolling(after: .milliseconds(40)))
        #expect(tick(&state, frame: frame.offsetBy(dx: 10, dy: 0), running: true, at: 0.04) == .keepPolling(after: .milliseconds(40)))
        #expect(state.everFoundSettings)
    }

    @Test func minimizedSettingsKeepsPollingWithoutEnd() {
        var state = Controller.GuideTrackingState()
        _ = tick(&state, frame: frame, running: true, at: 0)
        #expect(tick(&state, frame: nil, running: true, at: 1) == .keepPolling(after: .milliseconds(40)))
        #expect(tick(&state, frame: nil, running: true, at: 3600) == .keepPolling(after: .milliseconds(40)))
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
