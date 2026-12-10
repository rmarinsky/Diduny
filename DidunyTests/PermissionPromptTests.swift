import AppKit
@testable import Diduny
import XCTest

/// One window per permission: no Diduny alert before or over the system prompt.
@MainActor
final class PermissionPromptTests: XCTestCase {
    private var alerts = 0
    private var systemPrompts = 0
    private var openedSettings: [URL] = []
    private var shownNavigators: [PermissionType] = []

    private func makeManager(inputMonitoringGranted: Bool = false) -> PermissionManager {
        var system = PermissionSystem()
        system.accessibilityTrusted = { false }
        system.promptAccessibility = { self.systemPrompts += 1 }
        system.requestInputMonitoring = { self.systemPrompts += 1; return inputMonitoringGranted }
        system.requestScreenRecording = { self.systemPrompts += 1; return false }
        system.openSettings = { self.openedSettings.append($0) }
        system.showNavigator = { self.shownNavigators.append($0) }
        system.runAlert = { _ in self.alerts += 1; return true }
        return PermissionManager(system: system)
    }

    func testAllowInDidunyGoesStraightToTheSystemPrompt() async {
        let manager = makeManager()
        _ = await manager.ensureAccessibilityPermission(context: .settings)
        XCTAssertEqual([alerts, systemPrompts, openedSettings.count], [0, 1, 0])
    }

    func testASecondAllowOpensSystemSettingsWithoutAnAlert() async {
        let manager = makeManager()
        _ = await manager.ensureAccessibilityPermission(context: .settings)
        _ = await manager.ensureAccessibilityPermission(context: .settings)
        XCTAssertEqual([alerts, systemPrompts], [0, 1])
        XCTAssertEqual(openedSettings.map(\.absoluteString), ["x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility"])
    }

    func testAnUnexpectedRequestExplainsOnceAndShowsNoSecondAlert() async {
        let manager = makeManager()
        _ = await manager.ensureAccessibilityPermission(context: .autoPaste)
        XCTAssertEqual([alerts, systemPrompts, openedSettings.count], [1, 1, 0])
    }

    func testInputMonitoringOpensSystemSettingsOnlyAfterTheFirstRequest() throws {
        let name = "PermissionPromptTests-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: name))
        defer { defaults.removePersistentDomain(forName: name) }
        let manager = makeManager()

        XCTAssertFalse(manager.requestInputMonitoringAccess(defaults: defaults))
        XCTAssertTrue(openedSettings.isEmpty)

        XCTAssertFalse(manager.requestInputMonitoringAccess(defaults: defaults))
        XCTAssertEqual(openedSettings.map(\.absoluteString), ["x-apple.systempreferences:com.apple.preference.security?Privacy_ListenEvent"])
    }

    func testGrantedInputMonitoringOpensNothing() throws {
        let name = "PermissionPromptTests-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: name))
        defer { defaults.removePersistentDomain(forName: name) }
        defaults.set(true, forKey: PermissionManager.inputMonitoringAskedKey)

        XCTAssertTrue(makeManager(inputMonitoringGranted: true).requestInputMonitoringAccess(defaults: defaults))
        XCTAssertTrue(openedSettings.isEmpty)
    }

    // MARK: Screen Recording row in Settings > General

    func testScreenRecordingRowIsHiddenWhenGranted() {
        XCTAssertEqual(GeneralSettingsActions.screenRecordingRow(granted: true, asked: false), .hidden)
        XCTAssertEqual(GeneralSettingsActions.screenRecordingRow(granted: true, asked: true), .hidden)
    }

    func testScreenRecordingRowAllowsFirstThenOpensSystemSettings() {
        XCTAssertEqual(GeneralSettingsActions.screenRecordingRow(granted: false, asked: false), .allow)
        XCTAssertEqual(GeneralSettingsActions.screenRecordingRow(granted: false, asked: true), .openSettings)
    }

    func testScreenRecordingShowsOneWindowPerPress() async throws {
        let name = "PermissionPromptTests-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: name))
        defer { defaults.removePersistentDomain(forName: name) }
        let manager = makeManager()

        await manager.requestScreenRecordingAccess(defaults: defaults)
        XCTAssertEqual([alerts, systemPrompts, openedSettings.count], [0, 1, 0])
        XCTAssertTrue(defaults.bool(forKey: PermissionManager.screenRecordingAskedKey))

        await manager.requestScreenRecordingAccess(defaults: defaults)
        XCTAssertEqual([alerts, systemPrompts], [0, 1])
        XCTAssertEqual(openedSettings.map(\.absoluteString), ["x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture"])
        XCTAssertEqual(shownNavigators, [.screenRecording])
    }

    func testOpeningSystemSettingsShowsNavigatorForEveryPermissionType() {
        let manager = makeManager()
        let all: [PermissionType] = [.microphone, .accessibility, .screenRecording, .inputMonitoring, .calendars, .speechRecognition]
        for type in all {
            manager.openSystemSettingsForPermission(type)
        }
        XCTAssertEqual(shownNavigators, all)
        XCTAssertEqual(openedSettings.map(\.absoluteString), all.map(\.settingsURLString))
    }
}
