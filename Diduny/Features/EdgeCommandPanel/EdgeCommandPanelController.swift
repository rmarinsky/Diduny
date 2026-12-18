import AppKit
import SwiftUI

@MainActor
final class EdgeCommandPanelController: NSObject {
    static let shared = EdgeCommandPanelController()
    static let panelIdentifier = NSUserInterfaceItemIdentifier(
        "commandPanel"
    )

    weak var appDelegate: AppDelegate?
    private var panel: EdgeCommandPanel?
    var panelContentView: EdgeCommandPanelContentView?
    var model: EdgeCommandPanelModel?
    private let meetingRecordingStarter: ((MeetingPromptStart) -> Void)?
    /// Settings > Modes > Meeting for the prompt (WP-43). WP-13 replaces the default reader.
    private let meetingPromptDefaults: () -> MeetingPromptDefaults
    private var collapseTask: Task<Void, Never>?
    var dock: EdgeCommandPanelDock?
    var dragCursorOffset: NSPoint?

    // Collapsed-tab auto-hide state (the tab annoys people when it sits on
    // the screen edge permanently).
    private var tabAutoHideTask: Task<Void, Never>?
    private var edgeRevealGlobalMonitor: Any?
    private var edgeRevealLocalMonitor: Any?
    private var isTabHidden = false
    /// The display of the hidden tab; its docked edge is the hot zone.
    var hiddenTabScreen: NSScreen?
    private var revealDwell = EdgeRevealDwell()
    private var revealDwellTask: Task<Void, Never>?
    /// The hot zones while the tab is hidden; nil while it shows (IDLE-4).
    private var revealZones: EdgeRevealZones?
    private var screenParametersObserver: NSObjectProtocol?
    /// After the user click-restores a minimized live panel, keep it open for
    /// the rest of the session even if "show modal on start" is off.
    private var liveFeedbackRestoredByUser = false
    private var surfaceCloseObserver: NSObjectProtocol?

    init(
        meetingPromptDefaults: @escaping () -> MeetingPromptDefaults = EdgeCommandPanelController.todaysMeetingPromptDefaults,
        meetingRecordingStarter: ((MeetingPromptStart) -> Void)? = nil
    ) {
        self.meetingPromptDefaults = meetingPromptDefaults
        self.meetingRecordingStarter = meetingRecordingStarter
        super.init()
        surfaceCloseObserver = NotificationCenter.default.addObserver(
            forName: FloatingSurfacePresenter.didCloseNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated { self?.floatingSurfaceDidClose() }
        }
    }

    func configure(appDelegate: AppDelegate) {
        self.appDelegate = appDelegate
        EdgeCommandPanelDockMigration.runIfNeeded(SettingsStorage.shared)
        refreshModel()
        applySurfacePreference()
    }

    /// The edge panel exists only for the Floating modal surface. In Dynamic
    /// Notch mode nothing of it may be on screen — feedback lives in the
    /// notch. Called at launch and whenever the Settings picker changes.
    func applySurfacePreference() {
        // Never clobber an active live session (expanded or minimized to the
        // red-dot tab) or a meeting suggestion — those own the panel until
        // they dismiss themselves.
        let isBusy = model?.isShowingLiveFeedback == true
            || model?.isLiveFeedbackMinimized == true
            || model?.meetingSuggestion != nil
        if SettingsStorage.shared.recordingFeedbackSurface == .notch {
            // An active live-feedback session finishes on the panel (the
            // router snapshots the surface per session) — hide right after,
            // via dismissLiveFeedback → showCollapsed's notch guard.
            guard !isBusy else { return }
            hidePanelForNotchMode()
        } else {
            guard !isBusy else { return }
            showCollapsed()
        }
    }

    private func hidePanelForNotchMode() {
        collapseTask?.cancel()
        tabAutoHideTask?.cancel()
        removeEdgeRevealMonitors()
        isTabHidden = false
        model?.isShowingLiveFeedback = false
        model?.isLiveFeedbackMinimized = false
        model?.isExpanded = false
        concealPanel()
    }

    /// Hides the panel by fading it out instead of ordering it out of the
    /// window list — orderOut drops the visual-effect view's shape mask, and
    /// the material comes back with square corners on the next show.
    private func concealPanel() {
        guard let panel else { return }
        panel.ignoresMouseEvents = true
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0.25
            panel.animator().alphaValue = 0
        }
    }

    private func revealPanelIfConcealed() {
        guard let panel else { return }
        panel.ignoresMouseEvents = false
        guard panel.alphaValue < 1 else { return }
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0.15
            panel.animator().alphaValue = 1
        }
    }

    private func refreshModel() {
        let settings = SettingsStorage.shared
        let pair = settings.translationPair ?? settings.resolveTranslationLanguagePair()
        let isSignedIn = AuthService.hasStoredSession
        if let model {
            model.refresh(
                defaults: Self.currentDefaults(),
                pair: pair,
                yourLanguages: settings.yourLanguages,
                isSignedIn: isSignedIn
            )
            model.dropPickIfUnusable(Self.engineReadiness)
        } else {
            model = EdgeCommandPanelModel(
                defaults: Self.currentDefaults(),
                target: settings.defaultTranslationTargetLanguage,
                pair: pair,
                yourLanguages: settings.yourLanguages,
                isSignedIn: isSignedIn
            )
        }
    }

    func showCollapsed(autoHideAfter autoHideDelay: TimeInterval = EdgeCommandPanelAutoHidePolicy.delay) {
        // Minimized live owns the edge tab until click-restore or recording end.
        // Idle collapse must not wipe it into the ribbon command tab.
        if model?.isLiveFeedbackMinimized == true {
            presentMinimizedLiveTab()
            return
        }
        // In notch mode the panel must never surface, whatever path led here.
        guard SettingsStorage.shared.recordingFeedbackSurface != .notch else {
            hidePanelForNotchMode()
            return
        }
        collapseTask?.cancel()
        cancelTabAutoHide()
        let panel = panel ?? makePanel()
        self.panel = panel
        model?.isShowingLiveFeedback = false
        model?.isLiveFeedbackMinimized = false
        position(panel, presentation: .collapsed)
        refreshTabRootView()
        revealPanelIfConcealed()
        panel.orderFrontRegardless()
        scheduleTabAutoHide(after: autoHideDelay)
    }

    private func showExpanded() {
        guard EdgeCommandPanelMinimizedLivePolicy.shouldAllowHoverExpand(
            isLiveFeedbackMinimized: model?.isLiveFeedbackMinimized == true
        ) else { return }
        collapseTask?.cancel()
        cancelTabAutoHide()
        KeyboardFocusRing.shared.hide()
        refreshModel()
        let panel = panel ?? makePanel()
        self.panel = panel
        model?.isShowingLiveFeedback = false
        model?.isLiveFeedbackMinimized = false
        position(panel, presentation: commandPresentation)
        revealPanelIfConcealed()
        panel.orderFrontRegardless()
    }

    func showLiveFeedback(mode: RecordingMode) {
        // Phase updates keep calling this while recording. If the user hid the
        // live panel, leave it collapsed until they restore it intentionally.
        if model?.isLiveFeedbackMinimized == true {
            model?.meetingSuggestion = nil
            return
        }
        if shouldStartLiveFeedbackMinimized {
            model?.meetingSuggestion = nil
            model?.isShowingLiveFeedback = true
            model?.isLiveFeedbackMinimized = true
            presentMinimizedLiveTab()
            return
        }
        collapseTask?.cancel()
        cancelTabAutoHide()
        let panel = panel ?? makePanel()
        self.panel = panel
        model?.meetingSuggestion = nil
        // A fresh appearance morphs the edge tab into the panel. Phase updates
        // re-enter here while live, so only the first call animates.
        dismissTask?.cancel()
        let alreadyLive = model?.isShowingLiveFeedback == true && model?.isLiveFeedbackMinimized != true
        if !alreadyLive { KeyboardFocusRing.shared.hide() }
        let entrance = EdgeCommandPanelLiveEntrance.make(alreadyLive: alreadyLive, restoredByUser: liveFeedbackRestoredByUser)
        model?.isLiveFeedbackMinimized = false
        model?.isShowingLiveFeedback = true
        if entrance == .immediate {
            presentLiveImmediately(panel, presentation: .live(mode), entrance: entrance)
            return
        }
        let shouldMorph = entrance == .morph
        position(panel, presentation: .live(mode), morphFromTab: shouldMorph)
        if !shouldMorph { revealPanelIfConcealed() }
        panel.orderFrontRegardless()
    }

    /// Collapse the live recording panel to the edge tab without stopping capture.
    /// The red-dot tab auto-hides like the idle tab; edge hover brings it back,
    /// and only a click restores the transcript modal.
    func minimizeLiveFeedback() {
        guard model?.isShowingLiveFeedback == true || model?.isLiveFeedbackMinimized == true else { return }
        guard SettingsStorage.shared.recordingFeedbackSurface != .notch else { return }
        model?.isLiveFeedbackMinimized = true
        presentMinimizedLiveTab()
    }

    /// Re-assert the red-dot tab without clearing live/minimized flags, then
    /// schedule the usual edge-tab auto-hide.
    private func presentMinimizedLiveTab() {
        collapseTask?.cancel()
        cancelTabAutoHide()
        let panel = panel ?? makePanel()
        self.panel = panel
        model?.isShowingLiveFeedback = true
        model?.isLiveFeedbackMinimized = true
        position(panel, presentation: .collapsed)
        refreshTabRootView()
        revealPanelIfConcealed()
        panel.orderFrontRegardless()
        scheduleTabAutoHide()
    }

    private func restoreMinimizedLiveFeedback() {
        guard model?.isLiveFeedbackMinimized == true else { return }
        liveFeedbackRestoredByUser = true
        model?.isLiveFeedbackMinimized = false
        DictationOverlayController.shared.restoreAudioLevel()
        refreshTabRootView()
        showLiveFeedback(mode: DictationOverlayController.shared.store.mode)
    }

    private var shouldStartLiveFeedbackMinimized: Bool {
        SettingsStorage.shared.recordingFeedbackSurface == .compactPanel
            && !SettingsStorage.shared.showLiveTranscriptModal
            && !liveFeedbackRestoredByUser
    }

    func showMeetingSuggestion(_ meeting: DetectedMeeting) {
        collapseTask?.cancel()
        cancelTabAutoHide()
        refreshModel()
        let cloudAvailable = UsageService.canOfferCloudTranscription(
            hasStoredSession: AuthService.hasStoredSession,
            usage: UsageService.shared.cachedUsage
        )
        let suggestion = MeetingSuggestion.resolve(
            meeting: meeting,
            defaults: meetingPromptDefaults(),
            cloudAvailable: cloudAvailable
        )
        model?.presentMeetingSuggestion(suggestion)
        KeyboardFocusRing.shared.hide()
        model?.isShowingLiveFeedback = false
        let panel = panel ?? makePanel()
        self.panel = panel
        position(
            panel,
            presentation: .meetingSuggestion
        )
        revealPanelIfConcealed()
        panel.orderFrontRegardless()
    }

    @discardableResult
    func selectMeetingSuggestionSegment(_ segment: MeetingSegment) -> Bool {
        model?.selectMeetingSuggestionSegment(segment) ?? false
    }

    /// Settings > Modes (WP-13): "Starts in" and each segment's engine.
    static func todaysMeetingPromptDefaults() -> MeetingPromptDefaults {
        let modeDefaults = SettingsStorage.shared.modeDefaults
        return MeetingPromptDefaults(
            startsIn: modeDefaults.meetingStartsIn,
            engines: Dictionary(uniqueKeysWithValues: MeetingSegment.allCases.map { ($0, modeDefaults.engine(for: $0)) })
        )
    }

    func dismissMeetingSuggestion(id: UUID) {
        guard model?.meetingSuggestion?.meeting.id == id else { return }
        model?.dismissMeetingSuggestion(id: id)
        restoreConfiguredSurface()
    }

    func startMeetingRecording(fromSuggestionID id: UUID) {
        guard let suggestion = model?.consumeMeetingSuggestionStart(id: id) else { return }
        restoreConfiguredSurface()
        if let meetingRecordingStarter {
            meetingRecordingStarter(suggestion.start)
            return
        }
        guard let appDelegate,
              !appDelegate.hasAnyRecordingInProgress,
              appDelegate.canStartRecording(kind: .meeting)
        else { return }
        appDelegate.startMeetingRecording(from: suggestion.start)
    }

    func setMeetingSuggestionsEnabled(_ enabled: Bool) {
        model?.meetingSuggestionsEnabled = enabled
        SettingsStorage.shared.meetingSuggestionsEnabled = enabled
    }

    private func restoreConfiguredSurface() {
        if SettingsStorage.shared.recordingFeedbackSurface == .notch {
            hidePanelForNotchMode()
        } else {
            showCollapsed()
        }
    }

    // MARK: - Collapsed-tab auto-hide

    private func cancelTabAutoHide() {
        tabAutoHideTask?.cancel()
        revealDwellTask?.cancel()
        revealDwell = EdgeRevealDwell()
        removeEdgeRevealMonitors()
        isTabHidden = false
    }

    private func sharedEdges(of screen: NSScreen) -> Set<EdgeCommandPanelDockEdge> {
        EdgeCommandPanelPlacement.sharedEdges(of: screen.frame, among: NSScreen.screens.map(\.frame))
    }

    private func isPointerInEdgeZone(_ location: NSPoint, on screen: NSScreen?) -> Bool {
        guard let screen, let dock else { return false }
        return EdgeCommandPanelPlacement.edgeHotZoneContains(
            location,
            screenFrame: screen.frame,
            edge: dock.edge,
            sharedEdges: sharedEdges(of: screen)
        )
    }

    private func scheduleTabAutoHide(after delay: TimeInterval = EdgeCommandPanelAutoHidePolicy.delay) {
        #if DEBUG
            // `--ui-testing-command-panel-pinned`: the tab stays on screen (test-plan 2.2).
            guard !UITestHarness.isCommandPanelPinned else { return }
        #endif
        guard EdgeCommandPanelAutoHidePolicy.shouldSchedule(
            isLiveFeedbackMinimized: model?.isLiveFeedbackMinimized == true
        ) else { return }
        // On an edge shared with another display no hot zone could bring the tab back, so it stays.
        if let dock, let screen = panel?.screen, sharedEdges(of: screen).contains(dock.edge) { return }
        tabAutoHideTask?.cancel()
        tabAutoHideTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(delay))
            guard !Task.isCancelled, let self, let panel else { return }
            // Re-check after sleep — minimize may have started while we waited.
            guard EdgeCommandPanelAutoHidePolicy.shouldSchedule(
                isLiveFeedbackMinimized: model?.isLiveFeedbackMinimized == true
            ) else { return }
            guard EdgeCommandPanelAutoHidePolicy.shouldHide(
                pointer: NSEvent.mouseLocation,
                panelFrame: panel.frame,
                isDragging: dragCursorOffset != nil,
                isExpanded: model?.isExpanded == true,
                isShowingLiveFeedback: model?.isShowingLiveFeedback == true,
                isLiveFeedbackMinimized: model?.isLiveFeedbackMinimized == true,
                openSurfaceFrame: FloatingSurfacePresenter.shared.openSurfaceFrame,
                isPointerInEdgeZone: isPointerInEdgeZone(NSEvent.mouseLocation, on: panel.screen)
            ) else {
                // Busy or hovered — try again after another idle interval.
                scheduleTabAutoHide(after: delay)
                return
            }
            hideTab()
        }
    }

    private func hideTab() {
        guard let panel else { return }
        isTabHidden = true
        hiddenTabScreen = panel.screen
        slideTabOut(panel)
        installEdgeRevealMonitors()
    }

    /// The zones the dwell would accept: the hidden tab's screen, or every screen when it is unknown
    /// (the fallback in `revealTabIfPointerAtEdge`). An edge shared with another display never counts.
    private func makeRevealZones() -> EdgeRevealZones? {
        guard let dock else { return nil }
        let screens = hiddenTabScreen.map { [$0] } ?? NSScreen.screens
        return EdgeRevealZones(
            edge: dock.edge,
            zones: screens.map { .init(screenFrame: $0.frame, sharedEdges: sharedEdges(of: $0)) }
        )
    }

    /// One mouse move while the tab is hidden: runs on the main thread inline, with no `Task`, and does the
    /// screen work only near the edge or during a dwell.
    private func handleRevealMouseMove() {
        guard isTabHidden else { return }
        let location = NSEvent.mouseLocation
        if let revealZones, !revealZones.shouldTrack(location, dwellStarted: revealDwell.startedAt != nil) {
            return
        }
        revealTabIfPointerAtEdge(location)
    }

    /// Step one of two: the pointer rests on the docked edge for the dwell → the tab slides out. A held mouse
    /// button (a window drag, a selection) never reveals it.
    private func revealTabIfPointerAtEdge(_ location: NSPoint) {
        guard isTabHidden else { return }
        let screen = hiddenTabScreen
            ?? NSScreen.screens.first(where: { NSMouseInRect(location, $0.frame, false) })
        let now = ProcessInfo.processInfo.systemUptime
        let started = revealDwell.track(
            isInZone: isPointerInEdgeZone(location, on: screen),
            isMouseButtonHeld: NSEvent.pressedMouseButtons != 0,
            now: now
        )
        if revealDwell.startedAt == nil { revealDwellTask?.cancel() }
        guard started, let screen else { return }
        let dwell = EdgeCommandPanelRevealPolicy.dwell(screenFrame: screen.frame, visibleFrame: screen.visibleFrame)
        revealDwellTask?.cancel()
        revealDwellTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(dwell))
            guard !Task.isCancelled, let self, isTabHidden else { return }
            _ = revealDwell.track(
                isInZone: isPointerInEdgeZone(NSEvent.mouseLocation, on: screen),
                isMouseButtonHeld: NSEvent.pressedMouseButtons != 0,
                now: ProcessInfo.processInfo.systemUptime
            )
            guard revealDwell.isDue(now: ProcessInfo.processInfo.systemUptime, delay: dwell) else { return }
            revealHiddenTab(on: screen)
        }
    }

    private func revealHiddenTab(on screen: NSScreen) {
        guard let panel else { return }
        revealDwell = EdgeRevealDwell()
        isTabHidden = false
        removeEdgeRevealMonitors()
        // A minimized live tab must come back as the red-dot tab — never via
        // showCollapsed(), which would reset it to the idle command tab.
        refreshTabRootView()
        slideTabIn(panel, on: screen.visibleFrame)
        panel.orderFrontRegardless()
        scheduleTabAutoHide(after: EdgeCommandPanelRevealPolicy.retreatDelay)
    }

    private func installEdgeRevealMonitors() {
        guard edgeRevealGlobalMonitor == nil else { return }
        revealZones = makeRevealZones()
        // Monitors call back on the main thread.
        edgeRevealGlobalMonitor = NSEvent.addGlobalMonitorForEvents(matching: [.mouseMoved]) { [weak self] _ in
            MainActor.assumeIsolated { self?.handleRevealMouseMove() }
        }
        edgeRevealLocalMonitor = NSEvent.addLocalMonitorForEvents(matching: [.mouseMoved]) { [weak self] event in
            MainActor.assumeIsolated { self?.handleRevealMouseMove() }
            return event
        }
        // A display added, removed or moved changes the zones.
        screenParametersObserver = NotificationCenter.default.addObserver(
            forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self, self.isTabHidden else { return }
                self.revealZones = self.makeRevealZones()
            }
        }
    }

    private func removeEdgeRevealMonitors() {
        revealZones = nil
        if let screenParametersObserver {
            NotificationCenter.default.removeObserver(screenParametersObserver)
            self.screenParametersObserver = nil
        }
        if let edgeRevealGlobalMonitor {
            NSEvent.removeMonitor(edgeRevealGlobalMonitor)
            self.edgeRevealGlobalMonitor = nil
        }
        if let edgeRevealLocalMonitor {
            NSEvent.removeMonitor(edgeRevealLocalMonitor)
            self.edgeRevealLocalMonitor = nil
        }
    }

    func dismissLiveFeedback() {
        guard model?.isShowingLiveFeedback == true || model?.isLiveFeedbackMinimized == true else { return }
        if let panelContentView { EdgeCommandPanelLogoEntrance.end(on: panelContentView) }
        // Clear minimized first so showCollapsed proceeds to the idle ribbon tab.
        liveFeedbackRestoredByUser = false
        let store = DictationOverlayController.shared.store
        let wasExpanded = model?.isShowingLiveFeedback == true && model?.isLiveFeedbackMinimized != true
        model?.isLiveFeedbackMinimized = false
        model?.isShowingLiveFeedback = false
        // Stop: content fades first, then the panel folds back into its tab.
        guard wasExpanded, !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion else {
            store.contentRevealed = true
            showCollapsed()
            return
        }
        store.contentRevealed = false
        dismissTask?.cancel()
        dismissTask = Task { @MainActor [weak self] in
            try? await Task.sleep(for: .milliseconds(100))
            guard !Task.isCancelled, let self else { return }
            showCollapsed()
            store.contentRevealed = true
        }
    }

    private var dismissTask: Task<Void, Never>?

    #if DEBUG
        /// `--ui-testing-open=commandPanel.home`: the home, as a hover on the tab opens it.
        func expandForUITesting() {
            showExpanded()
        }
    #endif

    /// True while a live recording is hidden to the red-dot edge tab.
    var isLiveFeedbackMinimized: Bool {
        model?.isLiveFeedbackMinimized == true
    }

    private func setHovering(_ hovering: Bool) {
        // Minimized live recording restores only via click — hover must never expand.
        guard EdgeCommandPanelMinimizedLivePolicy.shouldAllowHoverExpand(
            isLiveFeedbackMinimized: model?.isLiveFeedbackMinimized == true
        ) else { return }
        guard model?.isShowingLiveFeedback != true, model?.meetingSuggestion == nil else { return }
        if hovering {
            guard model?.isExpanded != true else {
                collapseTask?.cancel()
                return
            }
            // Step two of two: the tab opens the panel once the pointer leaves the edge strip and is on the tab.
            guard !isPointerInEdgeZone(NSEvent.mouseLocation, on: panel?.screen) else { return }
            collapseTask?.cancel()
            tabAutoHideTask?.cancel()
            showExpanded()
        } else {
            guard model?.isExpanded == true else { return }
            collapseTask?.cancel()
            collapseTask = Task { [weak self] in
                try? await Task.sleep(for: .milliseconds(450))
                guard !Task.isCancelled, let self, let panel else { return }
                guard EdgeCommandPanelHoverPolicy.shouldCollapse(
                    pointer: NSEvent.mouseLocation,
                    panelFrame: panel.frame,
                    isDragging: dragCursorOffset != nil,
                    openSurfaceFrame: FloatingSurfacePresenter.shared.openSurfaceFrame
                ) else { return }
                showCollapsed(autoHideAfter: EdgeCommandPanelRevealPolicy.retreatDelay)
            }
        }
    }

    /// The panel stayed expanded while a menu or popup was open (`openSurfaceFrame`); collapse it now if the
    /// pointer is already outside, since no hover-exit event will come.
    private func floatingSurfaceDidClose() {
        guard let panel, EdgeCommandPanelHoverPolicy.shouldCollapseAfterSurfaceClose(
            pointer: NSEvent.mouseLocation,
            panelFrame: panel.frame,
            isExpanded: model?.isExpanded == true,
            isDragging: dragCursorOffset != nil
        ) else { return }
        setHovering(false)
    }

    private func dragPanel() {
        guard let panel else { return }
        collapseTask?.cancel()
        let cursor = NSEvent.mouseLocation
        if dragCursorOffset == nil {
            dragCursorOffset = NSPoint(x: cursor.x - panel.frame.minX, y: cursor.y - panel.frame.minY)
        }
        guard let dragCursorOffset else { return }
        panel.setFrameOrigin(NSPoint(x: cursor.x - dragCursorOffset.x, y: cursor.y - dragCursorOffset.y))
    }

    private func finishDraggingPanel() {
        guard let panel, dragCursorOffset != nil else { return }
        dragCursorOffset = nil
        let screen = activeScreen() ?? panel.screen ?? NSScreen.main
        let visibleFrame = screen?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        let newDock = EdgeCommandPanelPlacement.nearestDock(
            to: panel.frame,
            in: visibleFrame,
            excluding: screen.map(sharedEdges(of:)) ?? []
        )
        dock = newDock
        model?.dockEdge = newDock.edge
        SettingsStorage.shared.edgePanelDockEdge = newDock.edge.rawValue
        SettingsStorage.shared.edgePanelDockOffset = Double(newDock.offset)
        position(panel, presentation: currentPresentation, on: visibleFrame)
        if currentPresentation == .collapsed {
            scheduleTabAutoHide()
        }
    }

    private func openAccount() {
        appDelegate?.openMainWindow(section: .account)
    }

    private func makePanel() -> EdgeCommandPanel {
        let panel = EdgeCommandPanel(
            contentRect: NSRect(origin: .zero, size: EdgeCommandPanelPlacement.expandedSize),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        panel.identifier = Self.panelIdentifier
        // The window identifier is not the accessibility one (test-plan 2.1 window `commandPanel`).
        panel.setAccessibilityIdentifier(Self.panelIdentifier.rawValue)
        panel.isFloatingPanel = true
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient]
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hasShadow = true
        panel.hidesOnDeactivate = false
        panel.isMovable = false
        panel.isMovableByWindowBackground = false
        panel.acceptsMouseMovedEvents = true

        let contentView = EdgeCommandPanelContentView(
            tabView: makeTabView(),
            expandedView: makeExpandedView(),
            onHoverChange: { [weak self] hovering in
                #if DEBUG
                    // Pinned: no 450 ms collapse on mouse exit. Closing a menu outside still collapses.
                    if !hovering, UITestHarness.isCommandPanelPinned { return }
                #endif
                self?.setHovering(hovering)
            }
        )
        panelContentView = contentView
        panel.contentView = contentView
        return panel
    }

    private func makeTabView() -> EdgeCommandTabView {
        EdgeCommandTabView(
            model: model!,
            onExpand: { [weak self] in
                guard let self else { return }
                if model?.isLiveFeedbackMinimized == true {
                    restoreMinimizedLiveFeedback()
                } else {
                    showExpanded()
                }
            },
            onDrag: { [weak self] in self?.dragPanel() },
            onDragEnd: { [weak self] in self?.finishDraggingPanel() }
        )
    }

    private func makeExpandedView() -> EdgeCommandExpandedView {
        EdgeCommandExpandedView(
            model: model!,
            liveStore: DictationOverlayController.shared.store,
            onAction: { [weak self] action in self?.perform(action) },
            capabilities: Self.engineCapabilities,
            readiness: Self.engineReadiness,
            onEngineRow: { [weak self] row in self?.pickEngineRow(row) },
            onTarget: { [weak self] code in self?.model?.pickTarget(code) },
            onRecordings: { [weak self] in self?.appDelegate?.openMainWindow(section: .recordings) },
            onSettings: { [weak self] in self?.appDelegate?.openMainWindow(section: CommandHome.settingsSection) },
            onSignIn: { [weak self] in self?.openAccount() },
            onCopy: { DictationOverlayController.shared.copyCurrentTranscript() },
            onStop: { DictationOverlayController.shared.requestStop() },
            onDismissLive: { DictationOverlayController.shared.dismiss() },
            onMinimizeLive: { [weak self] in self?.minimizeLiveFeedback() },
            onSelectOutput: { DictationOverlayController.shared.selectOutput($0) },
            onStartMeetingSuggestion: { [weak self] id in
                self?.startMeetingRecording(fromSuggestionID: id)
            },
            onDismissMeetingSuggestion: { [weak self] id in
                self?.dismissMeetingSuggestion(id: id)
            },
            onMeetingSuggestionsEnabled: { [weak self] enabled in
                self?.setMeetingSuggestionsEnabled(enabled)
            },
            onCollapse: { [weak self] in self?.showCollapsed() },
            onDrag: { [weak self] in self?.dragPanel() },
            onDragEnd: { [weak self] in self?.finishDraggingPanel() },
            onCloseOutcome: { DictationOverlayController.shared.dismiss() },
            onNewRecording: { [weak self] in
                DictationOverlayController.shared.dismiss()
                self?.showExpanded()
            },
            onOpenRecording: { [weak self] id in
                MainWindowController.shared.requestedRecordingID = id
                self?.appDelegate?.openMainWindow(section: .recordings)
            },
            onCopyNew: { DictationOverlayController.shared.copyCurrentTranscript(onlyNew: true) }
        )
    }

    /// Force the tab hosting view to rebuild so red-dot vs ribbon updates immediately.
    private func refreshTabRootView() {
        guard model != nil else { return }
        panelContentView?.updateTabView(makeTabView())
    }

    private var commandPresentation: EdgeCommandPanelPresentation {
        // One layout now; WP-40 replaces the size.
        .commands(isCloud: true)
    }

    var currentPresentation: EdgeCommandPanelPresentation {
        guard let model else { return .collapsed }
        if model.meetingSuggestion != nil {
            return .meetingSuggestion
        }
        // Minimized live recording keeps the edge tab until click-restore.
        if model.isLiveFeedbackMinimized {
            return .collapsed
        }
        if model.isShowingLiveFeedback {
            return .live(DictationOverlayController.shared.store.mode)
        }
        return model.isExpanded ? commandPresentation : .collapsed
    }
}
