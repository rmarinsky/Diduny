import AppKit

@MainActor
final class DictationOverlayController {
    static let shared = DictationOverlayController()

    let store = LiveDictationOverlayStore()
    /// The outcome after Stop for the command panel (WP-42). Kept until the next recording.
    let outcomeStore = EdgeCommandOutcomeStore()
    /// When Stop was pressed; the outcome duration ends here and a paste before it is stale.
    private var stoppedAt: Date?
    /// The meeting stop flow hands over the library id before it reports success.
    private var outcomeRecordingID: UUID?

    /// Meetings: the saved library recording, for Open recording in the outcome.
    func setOutcomeRecordingID(_ id: UUID?) {
        outcomeRecordingID = id
    }
    private var autoHideTask: Task<Void, Never>?
    /// The phase a during-recording hint covers; a second hint in a row returns to it, not to the first hint.
    private var phaseUnderHint: LiveDictationOverlayPhase?
    private var outputPreviewTask: Task<Void, Never>?
    /// Failed preview requests in a row; each waits longer, and after three only new words retry.
    private var outputPreviewFailures = 0
    /// The translation quota ran out: no more preview requests until the next recording.
    private var outputPreviewQuotaExceeded = false
    private var onStopRequested: (@MainActor () async -> Void)?

    /// Surface captured when a feedback session starts. A recording finishes
    /// on the surface it started on even if the setting flips mid-recording;
    /// the new choice applies from the next session.
    private var activeSurface: RecordingFeedbackSurface?

    private var currentSurface: RecordingFeedbackSurface {
        activeSurface ?? SettingsStorage.shared.recordingFeedbackSurface
    }

    private var usesNotch: Bool {
        currentSurface == .notch
    }

    /// Whether the live panel is minimized to the edge tab, which shows no meter.
    private let isMinimized: @MainActor () -> Bool
    /// The newest level, shown at once when the minimized panel comes back.
    private var latestLevel: Float = 0

    /// `nil`: the shared edge panel decides.
    init(isMinimized: (@MainActor () -> Bool)? = nil) {
        self.isMinimized = isMinimized ?? { EdgeCommandPanelController.shared.isLiveFeedbackMinimized }
    }

    func setStopHandler(_ handler: (@MainActor () async -> Void)?) {
        onStopRequested = handler
    }

    func begin(mode: RecordingMode) {
        PasteMarkController.shared.clear()
        autoHideTask?.cancel()
        isNotchHandoffShowing = false
        beginSurfaceSession()
        cancelOutputPreview()
        store.reset(mode: mode)
        configureSession(mode: mode)
        stoppedAt = nil
        outcomeRecordingID = nil
        outcomeStore.clear()
        if !mode.isMeeting, SettingsStorage.shared.autoPaste {
            // Chromium and Electron need their tree on before Stop; turning it on now hides the build time.
            Task.detached(priority: .utility) { ChromiumAccessibility.prepareFrontmost() }
        }
        store.phase = .starting
        if usesNotch {
            NotchManager.shared.resumeRecording(mode: mode)
        } else {
            showPanel()
        }
    }

    func startRecording(mode: RecordingMode, micNotice: String? = nil) {
        PasteMarkController.shared.clear()
        autoHideTask?.cancel()
        beginSurfaceSession()
        if store.mode != mode {
            store.reset(mode: mode)
            configureSession(mode: mode)
        }
        // This is called again after each info message; announce a notice only the first time.
        let isNewNotice = micNotice != nil && micNotice != store.micNotice
        store.micNotice = micNotice
        store.phase = .recording
        if usesNotch {
            NotchManager.shared.startRecording(mode: mode)
            // The notch has no room for a lasting line, so it shows the notice once.
            if isNewNotice, let micNotice {
                NotchManager.shared.showInfoDuringRecording(message: micNotice, mode: mode, duration: 4)
            }
        } else {
            showPanel()
        }
    }

    func startFinalizing(mode: RecordingMode) {
        autoHideTask?.cancel()
        if store.mode != mode {
            store.mode = mode
        }
        cancelOutputPreview()
        stoppedAt = stoppedAt ?? Date()
        if mode.isMeeting {
            // The meeting timer stops at Stop; finalizing and the hand-off show the recorded length.
            store.endedAt = Date()
        }
        store.phase = .finalizing
        store.audioLevel = 0
        latestLevel = 0
        if !mode.isMeeting, SettingsStorage.shared.autoPaste {
            PasteMarkController.shared.beginWaiting { [weak self] in
                // No caret: the full landing plays in the header (Roman, 2026-11-10).
                guard let self, self.store.phase == .finalizing, !self.usesNotch else { return }
                self.store.headerLanding = .saving
                self.showPanel()
            }
        }
        if mode.isMeeting, !usesNotch {
            store.headerLanding = .saving
        }
        if usesNotch {
            NotchManager.shared.startProcessing(mode: mode)
        } else {
            showPanel()
        }
    }

    /// - Parameter recordingID: meetings, the library recording for Open recording.
    func showSuccess(text: String, recordingID: UUID? = nil) {
        autoHideTask?.cancel()
        if !text.isEmpty {
            store.finalText = text
            store.provisionalText = ""
        }
        let resultText = text.isEmpty ? store.finalText : text
        store.phase = .pasted
        store.audioLevel = 0
        latestLevel = 0
        if !store.mode.isMeeting {
            showDictationSuccess(resultText: resultText, recordingID: recordingID)
            return
        }
        PasteMarkController.shared.clear()
        if case .done = store.headerLanding { return }
        recordOutcome(resultText: resultText, recordingID: recordingID)
        if store.headerLanding == .saving, !usesNotch {
            finishHeaderLanding(line: outcomeStore.outcome?.subtitle(transcript: .ready) ?? String(localized: "Meeting saved"))
            return
        }
        if usesNotch {
            // The notch schedules its own dismissal and ends the session.
            NotchManager.shared.showSuccess(text: text)
            endSurfaceSession()
            return
        }
        // Floating surface: the outcome replaces the live view and closes as the success panel did.
        let delivery = outcomeStore.outcome?.delivery ?? .copied
        // A minimized panel has no outcome on screen; only the red-dot tab, which would stay stuck.
        if EdgeCommandPanelController.shared.isLiveFeedbackMinimized, delivery != .pasted {
            dismiss()
            return
        }
        showPanel()
        if let delay = Self.outcomeAutoHideDelay(delivery: delivery) {
            scheduleAutoHide(delay: delay)
        }
    }

    /// A meeting's Stop is saved and its transcript done or queued: the header logo closes its ring,
    /// pulses once, and the panel goes as the landing fades (Roman, 2026-11-10).
    private func finishHeaderLanding(line: String) {
        autoHideTask?.cancel()
        cancelOutputPreview()
        store.backgroundHandoffDetail = nil
        store.audioLevel = 0
        latestLevel = 0
        if EdgeCommandPanelController.shared.isLiveFeedbackMinimized {
            dismiss()
            return
        }
        // The held outcome would replace the header view once the phase reaches success.
        outcomeStore.clear()
        store.headerLanding = .done(line: line)
        showPanel()
        let delay = PasteMarkPlan.headerLandingDismissDelay(
            reduceMotion: NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        )
        autoHideTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(delay))
            guard !Task.isCancelled else { return }
            self?.dismiss()
        }
    }

    /// A meeting that needs the person (nothing transcribable, a failed stop): the outcome with the
    /// message and Open recording stays until closed. The notch keeps its 3 s line.
    func showMeetingNotice(_ message: String, isError: Bool = false) {
        guard outcomeStore.outcome?.notice != message else { return }
        if usesNotch || EdgeCommandPanelController.shared.isLiveFeedbackMinimized {
            isError ? showError(message: message) : showInfo(message: message, duration: 3.0)
            return
        }
        autoHideTask?.cancel()
        cancelOutputPreview()
        store.headerLanding = nil
        store.backgroundHandoffDetail = nil
        store.audioLevel = 0
        latestLevel = 0
        recordOutcome(resultText: "", recordingID: nil, notice: message, isError: isError)
        store.phase = .pasted
        showPanel()
    }

    /// Dictation and its translation: no result window (Roman, 2026-11-09). The logo plays at the
    /// caret and the panel closes; without a caret the header logo stays 1.5 s. A failed paste keeps
    /// the Copied outcome, its only message.
    private func showDictationSuccess(resultText: String, recordingID: UUID?) {
        let autoPaste = SettingsStorage.shared.autoPaste
        let pasted = Self.delivery(
            autoPaste: autoPaste, lastPaste: ClipboardService.shared.lastPaste, stoppedAt: stoppedAt
        ) == .pasted
        PasteMarkTrace.note("dictationSuccess autoPaste=\(autoPaste) pasted=\(pasted) lastPaste=\(String(describing: ClipboardService.shared.lastPaste)) stoppedAt=\(String(describing: stoppedAt)) notch=\(usesNotch) minimized=\(EdgeCommandPanelController.shared.isLiveFeedbackMinimized)")
        if pasted {
            let stop = stoppedAt
            let translation = if case .translation = store.mode { true } else { false }
            PasteMarkController.shared.land(offer: { caret in
                SelectionActionsController.shared.offerRewrite(of: resultText, translation: translation, at: caret)
            }) { [weak self] caretKnown in
                guard let self, self.stoppedAt == stop, self.store.phase == .pasted else { return }
                self.finishDictation(
                    PasteMarkPlan.dictationEnd(autoPaste: autoPaste, pasted: true, caretKnown: caretKnown),
                    resultText: resultText, recordingID: recordingID
                )
            }
        } else {
            PasteMarkController.shared.clear()
        }
        if usesNotch {
            recordOutcome(resultText: resultText, recordingID: recordingID)
            NotchManager.shared.showSuccess(text: resultText)
            endSurfaceSession()
            return
        }
        guard !pasted else { return }
        finishDictation(
            PasteMarkPlan.dictationEnd(autoPaste: autoPaste, pasted: false, caretKnown: false),
            resultText: resultText, recordingID: recordingID
        )
    }

    private func finishDictation(_ end: PasteMarkPlan.DictationEnd, resultText: String, recordingID: UUID?) {
        PasteMarkTrace.note("finishDictation end=\(end) minimized=\(EdgeCommandPanelController.shared.isLiveFeedbackMinimized)")
        guard !usesNotch else { return }
        autoHideTask?.cancel()
        if end == .closeNow || EdgeCommandPanelController.shared.isLiveFeedbackMinimized {
            dismiss()
            return
        }
        recordOutcome(resultText: resultText, recordingID: recordingID, headerOnly: end == .headerLogo)
        if end == .headerLogo, let title = outcomeStore.outcome?.title {
            // The same landing as at the caret, in the header: ring, one pulse, then the panel goes.
            finishHeaderLanding(line: title)
            return
        }
        showPanel()
    }

    /// Roman, 2026-11-09, replaces default 8: after a paste the outcome closes in 0.8 s. "Copied" (auto-paste
    /// off or a failed paste) stays until ×, New recording or the next recording.
    nonisolated static func outcomeAutoHideDelay(delivery: EdgeCommandOutcome.Delivery) -> TimeInterval? {
        delivery == .pasted ? 0.8 : nil
    }

    /// Two-way Cloud translation names the pair (WP-41 "EN ↔ UK"). One-direction engines name the
    /// target only, "→ UK" (decision 2A), as the tile caption does.
    static func meetingTranslationFlow(engine: EngineID, pair: TranslationLanguagePair) -> EdgeCommandOutcome.Flow {
        engine == .didunyCloud
            ? .meetingTranslation(pair: CommandHome.pairCodes(pair))
            : .meetingTranslation(pair: "→ " + pair.languageB.uppercased())
    }

    /// Builds the outcome for the stopped recording from the session (default 8, 02 Q11-Q12).
    private func recordOutcome(
        resultText: String,
        recordingID: UUID?,
        headerOnly: Bool = false,
        notice: String? = nil,
        isError: Bool = false
    ) {
        let end = stoppedAt ?? store.endedAt ?? Date()
        let duration = Int(max(end.timeIntervalSince(store.startedAt), 0).rounded())
        let flow: EdgeCommandOutcome.Flow = switch store.mode {
        case .meeting:
            .meeting
        case .meetingTranslation:
            Self.meetingTranslationFlow(engine: store.meetingTranslationEngine, pair: store.meetingTranslationPair)
        default:
            if store.selectedOutput.targetLanguage != nil {
                .dictationTranslation(languageName: store.selectedOutput.label)
            } else {
                .dictation
            }
        }
        outcomeStore.show(EdgeCommandOutcome(
            flow: flow,
            durationSeconds: duration,
            delivery: Self.delivery(
                autoPaste: SettingsStorage.shared.autoPaste,
                lastPaste: ClipboardService.shared.lastPaste,
                stoppedAt: stoppedAt
            ),
            resultText: flow.isMeeting ? "" : resultText,
            recordingID: recordingID ?? outcomeRecordingID,
            headerOnly: headerOnly,
            notice: notice,
            isError: isError
        ))
    }

    /// Pasted only for a paste of this recording; auto-paste off or a failed or older paste is copied.
    nonisolated static func delivery(
        autoPaste: Bool,
        lastPaste: Date?,
        stoppedAt: Date?
    ) -> EdgeCommandOutcome.Delivery {
        guard autoPaste, let lastPaste else { return .copied }
        if let stoppedAt, lastPaste < stoppedAt { return .copied }
        return .pasted
    }

    func showError(message: String) {
        PasteMarkController.shared.clearIfWaiting()
        if store.mode.isMeeting, store.headerLanding != nil {
            showMeetingNotice(message, isError: true)
            return
        }
        store.headerLanding = nil
        autoHideTask?.cancel()
        cancelOutputPreview()
        store.phase = .error(message)
        store.audioLevel = 0
        latestLevel = 0
        if usesNotch {
            NotchManager.shared.showError(message: message)
            endSurfaceSession()
            return
        }
        showPanel()
        // Time to read the message and click Sign in.
        scheduleAutoHide(delay: store.needsSignIn ? 12 : 3)
    }

    func showInfo(message: String, duration: TimeInterval = 1.5) {
        // Mid-recording toasts must not tear down a minimized live tab via
        // scheduleAutoHide → dismiss. Use the during-recording path instead.
        if EdgeCommandPanelController.shared.isLiveFeedbackMinimized {
            showInfoDuringRecording(message: message, mode: store.mode, duration: duration)
            return
        }
        autoHideTask?.cancel()
        cancelOutputPreview()
        store.headerLanding = nil
        store.phase = .info(message)
        store.audioLevel = 0
        latestLevel = 0
        if usesNotch {
            NotchManager.shared.showInfo(message: message, duration: duration)
            endSurfaceSession()
            return
        }
        showPanel()
        scheduleAutoHide(delay: duration)
    }

    /// True while the "Transcribing in background" hand-off is on screen.
    var isShowingBackgroundHandoff: Bool {
        store.backgroundHandoffDetail != nil || isNotchHandoffShowing || store.headerLanding != nil
    }

    /// The notch shows the hand-off itself; this keeps `.success` from hiding it early.
    private var isNotchHandoffShowing = false

    /// Stop handed the meeting to the transcription queue: say so for 2 s, then close.
    func showBackgroundHandoff(duration: TimeInterval = 2.0, detail: String? = nil) {
        recordOutcome(resultText: "", recordingID: nil)
        let message = String(localized: "Transcribing in background")
        autoHideTask?.cancel()
        cancelOutputPreview()
        store.audioLevel = 0
        latestLevel = 0
        if usesNotch {
            NotchManager.shared.showInfo(message: message, duration: duration)
            endSurfaceSession()
            isNotchHandoffShowing = true
            autoHideTask = Task { [weak self] in
                try? await Task.sleep(for: .seconds(duration))
                guard !Task.isCancelled else { return }
                await MainActor.run { self?.isNotchHandoffShowing = false }
            }
            return
        }
        // A panel the person minimized stays out of the way.
        if EdgeCommandPanelController.shared.isLiveFeedbackMinimized {
            dismiss()
            return
        }
        if store.headerLanding != nil {
            finishHeaderLanding(line: message)
            return
        }
        store.backgroundHandoffDetail = detail ?? String(localized: "The transcript will appear in Recordings.")
        store.phase = .info(message)
        showPanel()
        scheduleAutoHide(delay: duration)
    }

    /// The Diduny Cloud limit line at the top of the panel; the notch has no room for it, so it shows once there.
    func showCloudLimitNotice(_ notice: QuotaFallback.Notice) {
        guard store.cloudLimitNotice != notice else { return }
        store.cloudLimitNotice = notice
        if usesNotch {
            NotchManager.shared.showInfoDuringRecording(message: notice.message, mode: store.mode, duration: 4)
        }
    }

    func showInfoDuringRecording(message: String, mode: RecordingMode, duration: TimeInterval = 1.5) {
        if usesNotch {
            NotchManager.shared.showInfoDuringRecording(message: message, mode: mode, duration: duration)
            return
        }
        autoHideTask?.cancel()
        let savedPhase: LiveDictationOverlayPhase
        if case .info = store.phase, let underHint = phaseUnderHint {
            savedPhase = underHint
        } else {
            savedPhase = store.phase
        }
        phaseUnderHint = savedPhase
        let savedStart = store.startedAt
        store.mode = mode
        store.phase = .info(message)
        showPanel()
        autoHideTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(duration))
            guard !Task.isCancelled else { return }
            await MainActor.run {
                guard let self else { return }
                self.phaseUnderHint = nil
                self.store.startedAt = savedStart
                self.store.phase = savedPhase
                self.showPanel()
            }
        }
    }

    func hide() {
        // Toast auto-hide must not dismiss while the user hid the live panel
        // to the red-dot tab — recording is still active. Once Stop moved the
        // panel to finalizing/processing, the end of the stop must dismiss it.
        if EdgeCommandPanelController.shared.isLiveFeedbackMinimized {
            switch store.phase {
            case .starting, .recording:
                return
            default:
                break
            }
        }
        // A meeting saved with no transcript and nothing queued: the done moment, then the panel goes.
        if store.mode.isMeeting, store.headerLanding == .saving {
            finishHeaderLanding(line: String(localized: "Meeting saved"))
            return
        }
        if case .done = store.headerLanding { return }
        guard usesNotch || store.phase != .pasted || outcomeStore.outcome?.delivery == .pasted
            || outcomeStore.outcome?.headerOnly == true else { return }
        dismiss()
    }

    func dismiss() {
        PasteMarkController.shared.clearIfWaiting()
        outcomeStore.clear()
        autoHideTask?.cancel()
        cancelOutputPreview()
        autoHideTask = nil
        isNotchHandoffShowing = false
        store.audioLevel = 0
        latestLevel = 0
        store.backgroundHandoffDetail = nil
        store.headerLanding = nil
        if usesNotch {
            NotchManager.shared.hide()
        }
        // Always release the panel's live presentation too — it no-ops when
        // not shown, and covers a surface flip that happened mid-recording.
        EdgeCommandPanelController.shared.dismissLiveFeedback()
        endSurfaceSession()
    }

    func updateAudioLevel(_ level: Float) {
        let clamped = max(0, min(level, 1))
        latestLevel = clamped
        if usesNotch {
            NotchManager.shared.audioLevel = clamped
        } else if isMinimized() {
            // Nobody sees the meter: no panel render per level.
            if store.audioLevel != 0 { store.audioLevel = 0 }
        } else {
            store.audioLevel = clamped
        }
    }

    /// The minimized panel is back: show the current level at once (the pump sends only changes).
    func restoreAudioLevel() {
        guard !usesNotch else { return }
        store.audioLevel = latestLevel
    }

    /// Shows (or with nil hides) the "Stop after silence" countdown on the active surface.
    func updateSilenceCountdown(_ secondsLeft: Int?) {
        if usesNotch {
            NotchManager.shared.silenceCountdown = secondsLeft
        } else {
            store.silenceCountdown = secondsLeft
        }
    }

    func processTokens(_ tokens: [RealtimeToken]) {
        // The notch deliberately shows no live transcript — skip the token
        // pipeline entirely so it doesn't burn CPU with no UI attached.
        guard !usesNotch else { return }
        guard !tokens.isEmpty else { return }
        store.processTokens(tokens)
        let output = store.selectedOutput
        store.updateVoiceCommand()
        if store.selectedOutput != output {
            cancelOutputPreview()
            scheduleOutputPreview(delay: .zero)
        } else {
            scheduleOutputPreview()
        }
    }

    func configureOutput(native: DictationOutput, options: [DictationOutput], listensForVoiceCommands: Bool) {
        cancelOutputPreview()
        outputPreviewQuotaExceeded = false
        store.configureOutput(native: native, options: options, listensForVoiceCommands: listensForVoiceCommands)
    }

    /// Also serves Undo: picking any output ends a spoken command for this recording.
    func selectOutput(_ output: DictationOutput) {
        guard store.selectedOutput != output || store.voiceCommand != nil else { return }
        store.pickOutput(output)
        cancelOutputPreview()
        scheduleOutputPreview(delay: .zero)
    }

    /// Text-translates the spoken words so the panel previews the selected
    /// output. Throttled to one request in flight; the paste result is
    /// produced again at Stop from the final text.
    private func scheduleOutputPreview(delay: Duration = .milliseconds(600)) {
        guard outputPreviewTask == nil, !outputPreviewQuotaExceeded, needsOutputPreview else { return }
        outputPreviewTask = Task { [weak self] in
            try? await Task.sleep(for: delay)
            guard !Task.isCancelled, let self else { return }
            let output = store.selectedOutput
            guard needsOutputPreview, let target = output.targetLanguage,
                  let source = store.outputSourceText
            else {
                outputPreviewTask = nil
                return
            }
            let text: String?
            do {
                text = try await TextTranslationClient.requestTranslation(
                    sourceText: source,
                    sourceLanguage: "auto",
                    targetLanguage: target,
                    timeoutInterval: 5
                )
            } catch TranslationError.quotaExceeded {
                // A cancelled preview must not change the state of the one that replaced it.
                guard !Task.isCancelled else { return }
                // Retrying cannot help until the quota changes.
                outputPreviewQuotaExceeded = true
                outputPreviewTask = nil
                return
            } catch {
                text = nil
            }
            guard !Task.isCancelled else { return }
            guard let text else {
                // Offline or signed out: 1.5, 3, 6, then 12 s between tries, and no retry without new words.
                outputPreviewFailures += 1
                try? await Task.sleep(for: .milliseconds(1500 << min(outputPreviewFailures - 1, 3)))
                guard !Task.isCancelled else { return }
                outputPreviewTask = nil
                if outputPreviewFailures < 3 || store.outputSourceText != source { scheduleOutputPreview(delay: .zero) }
                return
            }
            outputPreviewFailures = 0
            outputPreviewTask = nil
            store.convertedPreview = (output: output, source: source, text: text)
            // Catch up with words spoken while the request was in flight.
            scheduleOutputPreview()
        }
    }

    private var needsOutputPreview: Bool {
        guard store.canStop, store.selectedOutput.targetLanguage != nil,
              let source = store.outputSourceText, store.isPreviewable
        else { return false }
        guard let preview = store.convertedPreview else { return true }
        return preview.output != store.selectedOutput || preview.source != source
    }

    func cancelOutputPreview() {
        outputPreviewTask?.cancel()
        outputPreviewTask = nil
        outputPreviewFailures = 0
    }

    func markSegmentBoundary() {
        guard !usesNotch else { return }
        store.markSegmentBoundary()
    }

    func updateConnectionStatus(_ status: RealtimeConnectionStatus) {
        guard !usesNotch else { return }
        store.connectionStatus = status
    }

    /// The session's engine and the Output menu's languages, read once at start.
    private func configureSession(mode: RecordingMode) {
        store.yourLanguages = SettingsStorage.shared.yourLanguages
        let job: STTJob? = switch mode {
        case .voice: .dictation
        case .translation: .dictationTranslation
        case .meeting: .meeting
        case .meetingTranslation: .meetingTranslation
        case .fileTranscription: nil
        }
        store.sessionEngine = job.flatMap { job in
            AppDelegate.current.flatMap { LiveSessionEngine.running($0.modeRoute(for: job), job: job) }
        }
    }

    private func beginSurfaceSession() {
        if activeSurface == nil {
            activeSurface = SettingsStorage.shared.recordingFeedbackSurface
        }
    }

    private func endSurfaceSession() {
        activeSurface = nil
    }

    /// `onlyNew`: the meeting panel's Copy new.
    func copyCurrentTranscript(onlyNew: Bool = false) {
        let text = onlyNew ? store.textSinceCopy : store.displayText
        guard !text.isEmpty else { return }
        ClipboardService.shared.copy(text: text, behavior: .raw)
        store.markCopied()
    }

    func requestStop() {
        guard let onStopRequested else { return }
        Task { @MainActor in
            await onStopRequested()
        }
    }

    private func showPanel() {
        EdgeCommandPanelController.shared.showLiveFeedback(mode: store.mode)
    }

    private func scheduleAutoHide(delay: TimeInterval) {
        autoHideTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(delay))
            guard !Task.isCancelled else { return }
            await MainActor.run {
                self?.hide()
            }
        }
    }
}
