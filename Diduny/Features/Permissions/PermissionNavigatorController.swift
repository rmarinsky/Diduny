import AppKit
import ApplicationServices
import AVFAudio
import CoreGraphics
import EventKit
import Speech
import SwiftUI

private final class PermissionNavigatorPanel: NSPanel {
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
}

/// Manages the floating Permission Navigator callout anchored to macOS System Settings.
/// Tracks System Settings position via `CGWindowListCopyWindowInfo` and polls the requested
/// permission passively so it celebrates grant and returns focus to Diduny automatically.
@MainActor
final class PermissionNavigatorController {
    static let shared = PermissionNavigatorController()

    private static let allowedFrontmostBundleIDs: Set<String> = [
        SystemSettingsWindowTracker.systemSettingsBundleID,
        "com.apple.SecurityAgent",
        "com.apple.CoreServicesUIAgent",
        "com.apple.LocalAuthentication.UIAgent",
    ]

    private var panel: PermissionNavigatorPanel?
    private var model: PermissionNavigatorModel?
    private var trackTask: Task<Void, Never>?
    private var pollTask: Task<Void, Never>?
    private var workspaceObserver: NSObjectProtocol?
    private var terminateObserver: NSObjectProtocol?
    private var hideAfterGrantTask: Task<Void, Never>?
    private var trackingState = GuideTrackingState()
    /// The tracking loop waits here while an unrelated app is frontmost (the panel is hidden then).
    private var activationWaiter: CheckedContinuation<Void, Never>?

    private init() {}

    func show(for permission: PermissionType) {
        dismiss()

        let model = PermissionNavigatorModel(permission: permission)
        self.model = model

        let hosting = NSHostingView(rootView: PermissionNavigatorView(model: model) { [weak self] in
            self?.dismiss()
        })

        let size = hosting.fittingSize
        let panel = PermissionNavigatorPanel(
            contentRect: NSRect(origin: .zero, size: size),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        panel.isFloatingPanel = true
        panel.hidesOnDeactivate = false
        panel.isReleasedWhenClosed = false
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient]
        panel.animationBehavior = .none
        panel.contentView = hosting
        self.panel = panel

        workspaceObserver = NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.didActivateApplicationNotification,
            object: nil,
            queue: .main
        ) { [weak self] notification in
            let bundleID = (notification.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication)?
                .bundleIdentifier
            Task { @MainActor [weak self] in
                self?.handleActivatedApp(bundleID: bundleID)
            }
        }

        // Settings quit: close the guide at once instead of noticing it on a later tick.
        terminateObserver = NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.didTerminateApplicationNotification,
            object: nil,
            queue: .main
        ) { [weak self] notification in
            let bundleID = (notification.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication)?
                .bundleIdentifier
            guard bundleID == SystemSettingsWindowTracker.systemSettingsBundleID else { return }
            Task { @MainActor [weak self] in
                guard let self, self.trackingState.everFoundSettings, self.model?.isGranted != true else { return }
                self.dismiss()
            }
        }

        startTracking()
        startPolling(permission: permission)
    }

    func dismiss() {
        trackTask?.cancel()
        trackTask = nil
        pollTask?.cancel()
        pollTask = nil
        hideAfterGrantTask?.cancel()
        hideAfterGrantTask = nil
        if let workspaceObserver {
            NSWorkspace.shared.notificationCenter.removeObserver(workspaceObserver)
            self.workspaceObserver = nil
        }
        if let terminateObserver {
            NSWorkspace.shared.notificationCenter.removeObserver(terminateObserver)
            self.terminateObserver = nil
        }
        resumeTracking()
        panel?.orderOut(nil)
        panel?.close()
        panel = nil
        model = nil
    }

    private func handleActivatedApp(bundleID: String?) {
        guard let panel, let model else { return }
        if model.isGranted { return }
        if bundleID == Bundle.main.bundleIdentifier {
            // User returned to Diduny manually; close the guide if permission is now granted.
            if Self.isGranted(model.permission) {
                completeGrant()
            }
            resumeTracking()
            return
        }
        if let bundleID, Self.allowedFrontmostBundleIDs.contains(bundleID) {
            if !panel.isVisible {
                updatePositionAndShow()
            }
            resumeTracking()
        } else {
            // Hide while the user focuses an unrelated app.
            panel.orderOut(nil)
        }
    }

    private func startTracking() {
        trackingState = GuideTrackingState()
        trackTask = Task { @MainActor [weak self] in
            while !Task.isCancelled {
                guard let self, let panel = self.panel, let model = self.model else { break }
                let settingsFrame = SystemSettingsWindowTracker.currentSettingsFrame()
                let settingsRunning = settingsFrame != nil || !NSRunningApplication
                    .runningApplications(withBundleIdentifier: SystemSettingsWindowTracker.systemSettingsBundleID)
                    .isEmpty
                let tick = Self.nextTick(
                    state: &self.trackingState, frame: settingsFrame, settingsRunning: settingsRunning,
                    panelVisible: panel.isVisible, allowedAppFrontmost: self.isFrontmostAppAllowed(), now: Date()
                )
                switch tick {
                case .dismiss:
                    self.dismiss()
                    return
                case .waitForActivation:
                    await self.waitForAllowedActivation()
                case let .keepPolling(after):
                    if let settingsFrame {
                        self.position(panel: panel, model: model, beside: settingsFrame)
                    } else if self.trackingState.everFoundSettings, settingsRunning {
                        // System Settings is minimized or on another Space: hide the guide, poll slowly.
                        if panel.isVisible { panel.orderOut(nil) }
                    }
                    try? await Task.sleep(for: after)
                }
            }
        }
    }

    private func waitForAllowedActivation() async {
        await withCheckedContinuation { continuation in
            resumeTracking()
            activationWaiter = continuation
        }
    }

    private func resumeTracking() {
        activationWaiter?.resume()
        activationWaiter = nil
    }

    struct GuideTrackingState: Equatable {
        var startedAt: Date?
        var missingSince: Date?
        var everFoundSettings = false
        var lastFrame: CGRect?
        var lastMoveAt: Date?
        var hiddenSince: Date?
    }

    enum GuideTick: Equatable {
        case keepPolling(after: Duration)
        /// An unrelated app is frontmost: wait until Settings, an allowed agent or Diduny is active again.
        case waitForActivation
        case dismiss
    }

    /// While the Settings window moves (and while it launches), so the guide follows a drag smoothly.
    static let guidePollInterval: Duration = .milliseconds(40)
    /// While the guide is shown and Settings stands still.
    static let guideStillPollInterval: Duration = .milliseconds(250)
    /// While Settings is minimized or on another Space and the guide is hidden.
    static let guideHiddenPollInterval: Duration = .seconds(1)
    /// The window counts as moving this long after its frame last changed.
    static let guideMoveWindow: TimeInterval = 1
    /// Time allowed for System Settings to launch before the guide gives up.
    static let guideLaunchAllowance: TimeInterval = 3
    /// The guide closes this long after System Settings quits.
    static let guideQuitAllowance: TimeInterval = 0.2
    /// Whether the guide closes by itself after the two limits below (P-04-4). Off until the owner answers:
    /// the spec's fallback ships the slower polling only.
    nonisolated static let guideClosesByItself = false
    /// The guide closes by itself after this long without a visible Settings window (P-04-4).
    static let guideHiddenLimit: TimeInterval = 10 * 60
    /// And after this long in all.
    static let guideLifetimeLimit: TimeInterval = 30 * 60

    /// One tracking step: updates `state` and says how long to wait, or that the guide should close.
    /// The caller positions the panel beside `frame`, or hides it while Settings runs without a window.
    nonisolated static func nextTick(
        state: inout GuideTrackingState,
        frame: CGRect?,
        settingsRunning: Bool,
        panelVisible: Bool,
        allowedAppFrontmost: Bool,
        now: Date,
        closesByItself: Bool = guideClosesByItself
    ) -> GuideTick {
        let startedAt = state.startedAt ?? now
        state.startedAt = startedAt
        if closesByItself, now.timeIntervalSince(startedAt) >= guideLifetimeLimit { return .dismiss }
        if let frame {
            state.everFoundSettings = true
            state.missingSince = nil
            state.hiddenSince = nil
            if frame != state.lastFrame {
                state.lastFrame = frame
                state.lastMoveAt = now
            }
            guard allowedAppFrontmost else { return .waitForActivation }
            let moving = state.lastMoveAt.map { now.timeIntervalSince($0) < guideMoveWindow } ?? false
            return .keepPolling(after: moving ? guidePollInterval : guideStillPollInterval)
        }
        if state.everFoundSettings, settingsRunning {
            let hiddenSince = state.hiddenSince ?? now
            state.hiddenSince = hiddenSince
            if closesByItself, now.timeIntervalSince(hiddenSince) >= guideHiddenLimit { return .dismiss }
            return .keepPolling(after: guideHiddenPollInterval)
        }
        let since = state.missingSince ?? now
        state.missingSince = since
        let limit = state.everFoundSettings ? guideQuitAllowance : guideLaunchAllowance
        return now.timeIntervalSince(since) >= limit ? .dismiss : .keepPolling(after: guidePollInterval)
    }

    private func isFrontmostAppAllowed() -> Bool {
        guard let bundleID = NSWorkspace.shared.frontmostApplication?.bundleIdentifier else { return false }
        return bundleID == Bundle.main.bundleIdentifier || Self.allowedFrontmostBundleIDs.contains(bundleID)
    }

    private func updatePositionAndShow() {
        guard let panel, let model,
              let settingsFrame = SystemSettingsWindowTracker.currentSettingsFrame()
        else { return }
        position(panel: panel, model: model, beside: settingsFrame)
    }

    private func position(panel: PermissionNavigatorPanel, model: PermissionNavigatorModel, beside settingsFrame: CGRect) {
        let visibleFrame = SystemSettingsWindowTracker.visibleFrame(for: settingsFrame)
        let fitting = panel.contentView?.fittingSize ?? panel.frame.size
        // Measure fit against the constant arrow-inclusive width so toggling `.none` never oscillates.
        let layoutSize = CGSize(width: max(fitting.width, PermissionNavigatorView.arrowInclusiveWidth), height: fitting.height)
        let placement = SystemSettingsWindowTracker.placement(
            settingsFrame: settingsFrame,
            panelSize: layoutSize,
            visibleFrame: visibleFrame
        )
        if model.arrowEdge != placement.arrowEdge {
            model.arrowEdge = placement.arrowEdge
        }
        let targetSize = panel.contentView?.fittingSize ?? fitting
        let targetFrame = NSRect(origin: placement.origin, size: targetSize)
        if abs(panel.frame.origin.x - targetFrame.origin.x) > 0.5
            || abs(panel.frame.origin.y - targetFrame.origin.y) > 0.5
            || abs(panel.frame.width - targetFrame.width) > 0.5
            || abs(panel.frame.height - targetFrame.height) > 0.5
        {
            panel.setFrame(targetFrame, display: true)
        }
        if !panel.isVisible && (model.isGranted || isFrontmostAppAllowed()) {
            panel.orderFrontRegardless()
            model.isVisible = true
        }
    }

    private func startPolling(permission: PermissionType) {
        pollTask = Task { @MainActor [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .milliseconds(350))
                guard let self, !Task.isCancelled else { break }
                if Self.isGranted(permission) {
                    self.completeGrant()
                    break
                }
            }
        }
    }

    private func completeGrant() {
        guard let model, !model.isGranted else { return }
        pollTask?.cancel()
        pollTask = nil
        model.isGranted = true
        hideAfterGrantTask = Task { @MainActor [weak self] in
            await PermissionManager.shared.refreshStatus()
            try? await Task.sleep(for: .milliseconds(750))
            guard let self, !Task.isCancelled else { return }
            self.dismiss()
            NSApp.activate(ignoringOtherApps: true)
        }
    }

    static func isGranted(_ permission: PermissionType) -> Bool {
        switch permission {
        case .microphone:
            AVAudioApplication.shared.recordPermission == .granted
        case .accessibility:
            AXIsProcessTrusted()
        case .screenRecording:
            CGPreflightScreenCaptureAccess()
        case .inputMonitoring:
            CGPreflightListenEventAccess()
        case .calendars:
            EKEventStore.authorizationStatus(for: .event) == .fullAccess
        case .speechRecognition:
            SFSpeechRecognizer.authorizationStatus() == .authorized
        }
    }
}
