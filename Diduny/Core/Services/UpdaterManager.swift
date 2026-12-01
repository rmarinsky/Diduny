import AppKit
import Combine
import Sparkle

@MainActor
final class UpdaterManager: NSObject {
    private var updaterController: SPUStandardUpdaterController!
    private var canCheckSubscription: AnyCancellable?

    /// True while a recording or transcription runs; a silent update waits until it is false.
    private let isBusy: () -> Bool
    private var waitTimer: Timer?
    private let status: UpdateStatus

    init(isBusy: @escaping () -> Bool, status: UpdateStatus? = nil) {
        self.isBusy = isBusy
        self.status = status ?? .shared
        super.init()
        updaterController = SPUStandardUpdaterController(
            startingUpdater: false,
            updaterDelegate: self,
            userDriverDelegate: self
        )
        canCheckSubscription = updaterController.updater.publisher(for: \.canCheckForUpdates)
            .sink { [weak self] in self?.status.canCheck = $0 }
        enforceAutomaticUpdates()
        updaterController.startUpdater()
    }

    func checkForUpdates() {
        updaterController.checkForUpdates(nil)
    }

    /// Reads the feed without downloading, for About. The result lands in `status.check`.
    /// Skipped while a result from the last 10 minutes is shown (each About visit used to read the feed).
    func checkForUpdateInformation() {
        guard updaterController.updater.canCheckForUpdates, status.needsInformationCheck() else { return }
        status.check = .checking
        updaterController.updater.checkForUpdateInformation()
    }

    /// Every update is mandatory: switch automatic checks and installs back on
    /// if the person turned them off in a Sparkle window. A launch argument
    /// (the UI tests pass `-SUEnableAutomaticChecks NO`) still wins.
    private func enforceAutomaticUpdates() {
        let arguments = UserDefaults.standard.volatileDomain(forName: UserDefaults.argumentDomain)
        guard arguments["SUEnableAutomaticChecks"] == nil else { return }
        let updater = updaterController.updater
        updater.automaticallyChecksForUpdates = true
        updater.automaticallyDownloadsUpdates = true
    }
}

// MARK: - SPUUpdaterDelegate

extension UpdaterManager: SPUUpdaterDelegate {
    /// A menu bar app is rarely quit, so install a downloaded update right away.
    /// The relaunch itself waits in `shouldPostponeRelaunchForUpdate`.
    func updater(
        _: SPUUpdater,
        willInstallUpdateOnQuit item: SUAppcastItem,
        immediateInstallationBlock immediateInstallHandler: @escaping () -> Void
    ) -> Bool {
        Log.app.info("Update \(item.displayVersionString) downloaded; installing when idle")
        immediateInstallHandler()
        return true
    }

    /// Every install passes here once, silent or started from a Sparkle window.
    /// Never relaunch during a recording or transcription.
    func updater(
        _: SPUUpdater,
        shouldPostponeRelaunchForUpdate item: SUAppcastItem,
        untilInvokingBlock installHandler: @escaping () -> Void
    ) -> Bool {
        guard isBusy() else {
            status.phase = .restarting
            return false
        }
        Log.app.info("Update \(item.displayVersionString) waits for the recording to finish")
        status.phase = .waiting(version: item.displayVersionString)
        status.isBusy = true
        status.restartNow = { [weak self] in self?.relaunch(installHandler) }
        let timer = Timer(timeInterval: 1, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                self.status.isBusy = self.isBusy()
                if !self.status.isBusy { self.relaunch(installHandler) }
            }
        }
        // .common keeps it firing while the status menu is open.
        RunLoop.main.add(timer, forMode: .common)
        waitTimer = timer
        return true
    }

    func updater(_: SPUUpdater, willDownloadUpdate item: SUAppcastItem, with _: NSMutableURLRequest) {
        status.phase = .downloading(version: item.displayVersionString)
    }

    func updater(_: SPUUpdater, didFindValidUpdate item: SUAppcastItem) {
        status.check = .available(latest: item.displayVersionString)
    }

    func updaterDidNotFindUpdate(_: SPUUpdater, error: any Error) {
        let latest = (error as NSError).userInfo[SPULatestAppcastItemFoundKey] as? SUAppcastItem
        let current = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "?"
        status.check = .upToDate(latest: latest?.displayVersionString ?? current)
    }

    /// A phase still shown when a cycle ends is stale: the download failed or was
    /// cancelled, the update window was closed, or the install failed.
    /// A check still running found neither an update nor "up to date": the feed failed.
    func updater(_: SPUUpdater, didFinishUpdateCycleFor _: SPUUpdateCheck, error _: (any Error)?) {
        stopWaiting()
        status.phase = .idle
        if status.check == .checking { status.check = .failed }
    }

    private func relaunch(_ installHandler: () -> Void) {
        stopWaiting()
        status.phase = .restarting
        installHandler()
    }

    private func stopWaiting() {
        waitTimer?.invalidate()
        waitTimer = nil
        status.restartNow = nil
    }
}

// MARK: - SPUStandardUserDriverDelegate

extension UpdaterManager: @preconcurrency SPUStandardUserDriverDelegate {
    var supportsGentleScheduledUpdateReminders: Bool { true }

    func standardUserDriverWillShowModalAlert() {
        showInDock()
    }

    func standardUserDriverDidReceiveUserAttention(forUpdate _: SUAppcastItem) {
        showInDock()
    }

    /// Show the app in the dock while the update window is visible so it can come to front.
    private func showInDock() {
        NSApp.setActivationPolicy(.regular)
        NSApp.activate(ignoringOtherApps: true)
    }

    func standardUserDriverWillFinishUpdateSession() {
        // Restore accessory (menu-bar-only) mode after update UI closes
        MainWindowController.shared.refreshActivationPolicy()
        enforceAutomaticUpdates()
    }
}
