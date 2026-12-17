import AppKit
@testable import Diduny
import Testing

/// IDLE-5: the selection button keeps only the monitors that can act.
@MainActor
struct SelectionActionsMonitorTests {
    private func controller(enabled: Bool) -> (SelectionActionsController, FakeEventMonitoring, IsolatedSettings) {
        let box = IsolatedSettings("SelectionMonitors")
        box.settings.selectionActionsEnabled = enabled
        let fake = FakeEventMonitoring()
        return (SelectionActionsController(settings: box.settings, monitors: fake), fake, box)
    }

    @Test("feature off: start installs no monitor")
    func featureOffInstallsNoGlobalMonitor() {
        let (controller, fake, box) = controller(enabled: false)
        controller.start()
        #expect(fake.masks(.global).isEmpty)
        #expect(fake.masks(.local).isEmpty)
        withExtendedLifetime(box) {}
    }

    @Test("feature on: the left mouse down and up and the keys, no scroll and no drag")
    func featureOnInstallsMouseDownUpAndKeys() {
        let (controller, fake, box) = controller(enabled: true)
        controller.start()
        #expect(fake.masks(.global) == [[.leftMouseDown, .leftMouseUp], [.keyDown, .flagsChanged]])
        #expect(fake.masks(.local) == [[.leftMouseDown, .leftMouseUp]])
        withExtendedLifetime(box) {}
    }

    #if DEBUG
        @Test("feature off: the offer adds the events that dismiss it, and hiding removes them")
        func offerAddsDismissEventsAndHideRemovesThem() {
            let (controller, fake, box) = controller(enabled: false)
            controller.start()
            controller.showOfferForUITesting(
                text: "hello", end: CGRect(x: 200, y: 200, width: 1, height: 16), appName: "Notes", stage: "shown"
            )
            let shown = fake.masks(.global)
            #expect(shown.count == 1)
            #expect(shown.first?.isSuperset(of: [.leftMouseDown, .leftMouseUp, .rightMouseDown, .otherMouseDown, .scrollWheel]) == true)
            #expect(shown.first?.contains(.keyDown) == false)
            controller.hideAll(animated: false)
            #expect(fake.masks(.global).isEmpty)
            #expect(fake.masks(.local).isEmpty)
            withExtendedLifetime(box) {}
        }
    #endif

    @Test("switching the setting removes and reinstalls the monitors")
    func toggleSettingReinstalls() {
        let (controller, fake, box) = controller(enabled: true)
        controller.start()
        box.settings.selectionActionsEnabled = false
        controller.selectionSettingChanged()
        #expect(fake.installed.isEmpty)
        box.settings.selectionActionsEnabled = true
        controller.selectionSettingChanged()
        #expect(fake.masks(.global) == [[.leftMouseDown, .leftMouseUp], [.keyDown, .flagsChanged]])
        #expect(fake.masks(.local).count == 1)
    }

    @Test("a setting change before start installs nothing")
    func settingChangeBeforeStartIsNoOp() {
        let (controller, fake, box) = controller(enabled: true)
        controller.selectionSettingChanged()
        #expect(fake.installed.isEmpty)
        withExtendedLifetime(box) {}
    }

    @Test("mouse masks: off and hidden is empty, on is down/up, shown adds right, other and scroll")
    func mouseMasks() {
        #expect(SelectionActionRules.globalMouseMask(enabled: false, visible: false).isEmpty)
        #expect(SelectionActionRules.globalMouseMask(enabled: true, visible: false) == [.leftMouseDown, .leftMouseUp])
        let shown: NSEvent.EventTypeMask = [.leftMouseDown, .leftMouseUp, .rightMouseDown, .otherMouseDown, .scrollWheel]
        #expect(SelectionActionRules.globalMouseMask(enabled: false, visible: true) == shown)
        #expect(SelectionActionRules.globalMouseMask(enabled: true, visible: true) == shown)
    }

    @Test("a drag is more than 4 pt between down and up")
    func dragDistance() {
        #expect(SelectionActionRules.dragged(from: .zero, to: CGPoint(x: 10, y: 0)))
        #expect(!SelectionActionRules.dragged(from: .zero, to: CGPoint(x: 2, y: 2)))
        #expect(!SelectionActionRules.dragged(from: nil, to: CGPoint(x: 100, y: 100)))
    }
}
