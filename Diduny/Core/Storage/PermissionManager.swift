import AppKit
import ApplicationServices
import AVFAudio
import CoreGraphics
import Foundation

/// What the permission flow asks of macOS. Tests replace it.
struct PermissionSystem {
    var accessibilityTrusted: () -> Bool = { AXIsProcessTrusted() }
    var promptAccessibility: () -> Void = {
        let options = [kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary
        AXIsProcessTrustedWithOptions(options)
    }
    var requestInputMonitoring: () -> Bool = { CGRequestListenEventAccess() }
    var requestScreenRecording: () async -> Bool = { await SystemAudioCaptureService.requestPermission() }
    var openSettings: (URL) -> Void = { NSWorkspace.shared.open($0) }
    var showNavigator: @MainActor (PermissionType) -> Void = { PermissionNavigatorController.shared.show(for: $0) }
    var runAlert: (NSAlert) -> Bool = { $0.runModal() == .alertFirstButtonReturn }
}

/// Manages all permission requests for the app
@MainActor
final class PermissionManager {
    static let shared = PermissionManager()
    static let inputMonitoringAskedKey = "_diduny_input_monitoring_asked"
    static let screenRecordingAskedKey = "_diduny_screen_recording_asked"

    private let system: PermissionSystem
    /// macOS shows its Accessibility prompt once per launch.
    private var askedForAccessibility = false

    // MARK: - Permission Status

    struct PermissionStatus {
        var microphone: Bool = false
        var screenRecording: Bool = false
        var accessibility: Bool = false

        var allGranted: Bool {
            microphone && accessibility && screenRecording
        }
    }

    private(set) var status = PermissionStatus()

    init(system: PermissionSystem = PermissionSystem()) {
        self.system = system
        NotificationCenter.default.addObserver(
            forName: NSApplication.didBecomeActiveNotification,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            guard let self else { return }
            Task { @MainActor in
                await self.refreshStatus()
            }
        }

        Task { @MainActor in
            await self.refreshStatus()
        }
    }

    // MARK: - Individual Permission Requests (Async)

    func requestMicrophonePermission() async -> Bool {
        let recordPermission = AVAudioApplication.shared.recordPermission

        switch recordPermission {
        case .granted:
            Log.app.info("Microphone permission already granted")
            return true

        case .undetermined:
            Log.app.info("Microphone permission not determined, requesting...")
            let granted = await AVAudioApplication.requestRecordPermission()
            Log.app.info("Microphone permission request result: \(granted, privacy: .public)")
            return granted

        case .denied:
            Log.app.info("Microphone permission denied")
            return false

        @unknown default:
            return false
        }
    }

    /// Request microphone permission - shows system dialog if not determined,
    /// or opens System Settings if denied
    func ensureMicrophonePermission(context: PermissionRequestContext = .general) async -> Bool {
        let recordPermission = AVAudioApplication.shared.recordPermission

        switch recordPermission {
        case .granted:
            return true

        case .undetermined:
            guard !context.showsRequestGate || showPermissionGate(for: .microphone, mode: .request, context: context) else {
                return false
            }
            Log.app.info("Requesting microphone permission...")
            let granted = await AVAudioApplication.requestRecordPermission()
            await refreshStatus()
            if !granted {
                showSettingsGate(for: .microphone, context: context)
            }
            return granted

        case .denied:
            Log.app.info("Microphone permission denied, prompting user to open Settings")
            showSettingsGate(for: .microphone, context: context)
            return false

        @unknown default:
            return false
        }
    }

    func checkAccessibilityPermission() -> Bool {
        system.accessibilityTrusted()
    }

    func requestAccessibilityPermission() {
        askedForAccessibility = true
        system.promptAccessibility()
    }

    /// macOS asks for Input Monitoring once. System Settings opens only on a later request,
    /// so it does not come up together with the system prompt.
    @discardableResult
    func requestInputMonitoringAccess(defaults: UserDefaults = .standard) -> Bool {
        if system.requestInputMonitoring() { return true }
        if defaults.bool(forKey: Self.inputMonitoringAskedKey) {
            openSystemSettingsForPermission(.inputMonitoring)
        }
        defaults.set(true, forKey: Self.inputMonitoringAskedKey)
        return false
    }

    /// Truly passive screen-recording check. Does NOT trigger the system permission dialog
    /// even when status is undetermined — uses CGPreflightScreenCaptureAccess(), which
    /// merely inspects the TCC database. Use this from the permission-gate startup logic
    /// so we don't surface the Screen Recording prompt before the user reaches that step.
    nonisolated func checkScreenRecordingPermissionPassive() -> Bool {
        CGPreflightScreenCaptureAccess()
    }

    /// Request screen recording permission - this triggers the system permission dialog
    /// by attempting to access SCShareableContent
    func requestScreenRecordingPermission() async -> Bool {
        // Skip if already granted
        if status.screenRecording || checkScreenRecordingPermissionPassive() {
            Log.app.info("Screen recording permission already granted")
            status.screenRecording = true
            return true
        }

        Log.app.info("Requesting screen recording permission...")
        UserDefaults.standard.set(true, forKey: Self.screenRecordingAskedKey)

        // Calling SCShareableContent.excludingDesktopWindows triggers the permission dialog
        // if permission hasn't been determined yet
        let granted = await SystemAudioCaptureService.requestPermission()

        // Update cached status
        status.screenRecording = granted

        if granted {
            Log.app.info("Screen recording permission granted")
        } else {
            Log.app.info("Screen recording permission not granted")
        }

        return granted
    }

    /// The row in Settings > General. macOS asks for Screen Recording once; a later press opens
    /// System Settings, so each press shows one window.
    @discardableResult
    func requestScreenRecordingAccess(defaults: UserDefaults = .standard) async -> Bool {
        if defaults.bool(forKey: Self.screenRecordingAskedKey) {
            openSystemSettingsForPermission(.screenRecording)
            return false
        }
        defaults.set(true, forKey: Self.screenRecordingAskedKey)
        return await system.requestScreenRecording()
    }

    /// Ensure screen recording permission. Shows a Diduny-owned explanation first,
    /// then triggers macOS' Screen Recording access flow only if the user agrees.
    func ensureScreenRecordingPermission(context: PermissionRequestContext = .general) async -> Bool {
        if checkScreenRecordingPermissionPassive() {
            status.screenRecording = true
            return true
        }

        guard !context.showsRequestGate || showPermissionGate(for: .screenRecording, mode: .request, context: context) else {
            return false
        }

        let granted = await requestScreenRecordingPermission()

        if !granted {
            Log.app.info("Screen recording permission not granted, opening System Settings")
            showSettingsGate(for: .screenRecording, context: context)
        }

        return granted
    }

    func ensureAccessibilityPermission(context: PermissionRequestContext = .general) async -> Bool {
        if checkAccessibilityPermission() {
            status.accessibility = true
            return true
        }

        guard !context.showsRequestGate || showPermissionGate(for: .accessibility, mode: .request, context: context) else {
            return false
        }

        // The system prompt has its own "Open System Settings" button. Once it was shown,
        // only System Settings can turn the switch on. The status refreshes when Diduny is active again.
        if askedForAccessibility {
            openSystemSettingsForPermission(.accessibility)
        } else {
            requestAccessibilityPermission()
        }
        return checkAccessibilityPermission()
    }

    func ensurePermission(_ type: PermissionType, context: PermissionRequestContext = .general) async -> Bool {
        switch type {
        case .microphone:
            return await ensureMicrophonePermission(context: context)
        case .accessibility:
            return await ensureAccessibilityPermission(context: context)
        case .screenRecording:
            return await ensureScreenRecordingPermission(context: context)
        case .inputMonitoring:
            return requestInputMonitoringAccess()
        case .calendars, .speechRecognition:
            openSystemSettingsForPermission(type)
            return PermissionNavigatorController.isGranted(type)
        }
    }

    // MARK: - Helper Methods

    /// Refresh permission status passively - only checks current status without triggering any dialogs
    /// Note: Screen recording cannot be checked passively, so we keep the last known state
    func refreshStatus() async {
        // Check microphone status passively (no dialog)
        status.microphone = AVAudioApplication.shared.recordPermission == .granted

        // Check accessibility passively (this is always passive)
        status.accessibility = checkAccessibilityPermission()

        status.screenRecording = checkScreenRecordingPermissionPassive()
    }

    /// Show individual permission alert
    func showPermissionAlert(for type: PermissionType) {
        Task {
            let context: PermissionRequestContext = switch type {
            case .accessibility:
                .autoPaste
            case .microphone, .screenRecording, .inputMonitoring, .calendars, .speechRecognition:
                .general
            }
            _ = await ensurePermission(type, context: context)
        }
    }

    @discardableResult
    private func showPermissionGate(
        for type: PermissionType,
        mode: PermissionPromptMode,
        context: PermissionRequestContext
    ) -> Bool {
        let alert = NSAlert()
        alert.messageText = String(localized: "\(type.displayName) Access Needed")
        alert.informativeText = type.explanation(for: context, mode: mode)
        alert.alertStyle = .informational
        if let icon = NSImage(systemSymbolName: type.symbolName, accessibilityDescription: type.displayName) {
            alert.icon = icon
        }
        alert.addButton(withTitle: mode.primaryButtonTitle)
        alert.addButton(withTitle: String(localized: "Not Now"))

        NSApp.activate(ignoringOtherApps: true)
        return system.runAlert(alert)
    }

    private func showSettingsGate(for type: PermissionType, context: PermissionRequestContext) {
        if showPermissionGate(for: type, mode: .settings, context: context) {
            openSystemSettingsForPermission(type)
        }
    }

    func openSystemSettingsForPermission(_ type: PermissionType) {
        if let url = URL(string: type.settingsURLString) {
            system.openSettings(url)
            system.showNavigator(type)
        }
    }
}

// MARK: - Permission Types

enum PermissionType: Equatable {
    case microphone
    case accessibility
    case screenRecording
    case inputMonitoring
    case calendars
    case speechRecognition

    var settingsURLString: String {
        switch self {
        case .microphone:
            "x-apple.systempreferences:com.apple.preference.security?Privacy_Microphone"
        case .accessibility:
            "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility"
        case .screenRecording:
            "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture"
        case .inputMonitoring:
            "x-apple.systempreferences:com.apple.preference.security?Privacy_ListenEvent"
        case .calendars:
            "x-apple.systempreferences:com.apple.preference.security?Privacy_Calendars"
        case .speechRecognition:
            "x-apple.systempreferences:com.apple.preference.security?Privacy_SpeechRecognition"
        }
    }

    var displayName: String {
        switch self {
        case .microphone: String(localized: "Microphone")
        case .accessibility: String(localized: "Accessibility")
        case .screenRecording: String(localized: "Screen Recording")
        case .inputMonitoring: String(localized: "Input Monitoring")
        case .calendars: String(localized: "Calendars")
        case .speechRecognition: String(localized: "Speech Recognition")
        }
    }

    var symbolName: String {
        switch self {
        case .microphone: "mic.fill"
        case .accessibility: "accessibility"
        case .screenRecording: "rectangle.on.rectangle"
        case .inputMonitoring: "keyboard"
        case .calendars: "calendar"
        case .speechRecognition: "waveform"
        }
    }

    var settingsPath: String {
        switch self {
        case .microphone: "System Settings > Privacy & Security > Microphone"
        case .accessibility: "System Settings > Privacy & Security > Accessibility"
        case .screenRecording: "System Settings > Privacy & Security > Screen & System Audio Recording"
        case .inputMonitoring: "System Settings > Privacy & Security > Input Monitoring"
        case .calendars: "System Settings > Privacy & Security > Calendars"
        case .speechRecognition: "System Settings > Privacy & Security > Speech Recognition"
        }
    }

    func explanation(for context: PermissionRequestContext, mode: PermissionPromptMode) -> String {
        let action = context.blockedAction(for: self)
        switch mode {
        case .request:
            return """
            Diduny can't \(action) because \(displayName) access is missing.

            \(reason)

            Do you want to grant access now?
            """
        case .settings:
            return """
            Diduny still can't \(action) because \(displayName) access is not enabled.

            Enable it in \(settingsPath), then return to Diduny.
            """
        }
    }

    private var reason: String {
        switch self {
        case .microphone:
            "This lets Diduny capture your voice for dictation and translation."
        case .accessibility:
            "This lets Diduny paste the finished text into the app you were using. It does not read or control apps unless you trigger a Diduny action."
        case .screenRecording:
            "macOS uses this permission for system audio capture in calls and meetings. Diduny records audio for transcription, not your screen video."
        case .inputMonitoring:
            "This lets Diduny detect modifier shortcuts such as Double Shift or Double Option from any app."
        case .calendars:
            "This lets Diduny read upcoming meetings, show reminders, and link recordings on this Mac."
        case .speechRecognition:
            "This lets Diduny run Apple on-device speech recognition when selected."
        }
    }
}

enum PermissionRequestContext {
    case dictation
    case translation
    case meetingRecording
    case meetingTranslation
    case autoPaste
    case settings
    case general

    /// The user pressed "Allow" in Diduny: the explanation alert before the system prompt is skipped.
    var showsRequestGate: Bool { self != .settings }

    func blockedAction(for type: PermissionType) -> String {
        switch self {
        case .dictation:
            "start dictation"
        case .translation:
            "start voice translation"
        case .meetingRecording:
            "record meeting audio"
        case .meetingTranslation:
            "translate meeting audio"
        case .autoPaste:
            "paste the transcript automatically"
        case .settings:
            "enable this permission"
        case .general:
            switch type {
            case .microphone:
                "record audio"
            case .accessibility:
                "control paste actions"
            case .screenRecording:
                "capture meeting audio"
            case .inputMonitoring:
                "detect global keyboard shortcuts"
            case .calendars:
                "read upcoming meetings"
            case .speechRecognition:
                "run Apple speech recognition"
            }
        }
    }
}

enum PermissionPromptMode {
    case request
    case settings

    var primaryButtonTitle: String {
        switch self {
        case .request: "Grant Access"
        case .settings: "Open System Settings"
        }
    }
}
