import AppKit
@testable import Diduny
import Testing

/// IDLE-5 safety net: the monitors the selection button installs today, whatever the setting.
@MainActor
struct SelectionActionsMonitorCharacterizationTests {
    @Test("start installs today's monitors, on and off alike", arguments: [true, false])
    func startInstallsTodaysMonitors(enabled: Bool) {
        let box = IsolatedSettings("SelectionMonitorsC1")
        box.settings.selectionActionsEnabled = enabled
        let fake = FakeEventMonitoring()
        let controller = SelectionActionsController(settings: box.settings, monitors: fake)
        controller.start()
        #expect(fake.masks(.global) == [
            [.leftMouseDown, .leftMouseDragged, .leftMouseUp, .rightMouseDown, .otherMouseDown, .scrollWheel],
            [.keyDown, .flagsChanged]
        ])
        #expect(fake.masks(.local) == [[.leftMouseDown, .leftMouseDragged, .leftMouseUp]])
    }
}
