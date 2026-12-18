import AppKit
import Combine
import Foundation

enum VoiceDictationPersistenceError: LocalizedError {
    case recordingNotSaved(recoveryPreserved: Bool)

    var errorDescription: String? {
        switch self {
        case let .recordingNotSaved(recoveryPreserved):
            recoveryPreserved
                ? "Couldn't save this dictation. Its audio was preserved for recovery."
                : "Couldn't save this dictation."
        }
    }
}

func requireNonemptyVoiceDictation(_ text: String) throws -> String {
    guard !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
        throw TranscriptionError.emptyTranscription
    }
    return text
}

func requireSavedSetupRecording(
    _ recordingID: UUID?,
    required: Bool,
    recoveryPreserved: Bool
) throws {
    guard !required || recordingID != nil else {
        throw VoiceDictationPersistenceError.recordingNotSaved(
            recoveryPreserved: recoveryPreserved
        )
    }
}

func preserveVoiceRecovery(
    audioData: Data,
    startTime: Date,
    manager: RecoveryStateManager = .shared
) -> Bool {
    let url = manager.makeRecordingURL()
    do {
        try audioData.write(to: url, options: .atomic)
        let saved = manager.saveState(
            RecoveryState(
                tempFilePath: url.path,
                startTime: startTime,
                recordingType: .voice
            )
        )
        if !saved {
            try? FileManager.default.removeItem(at: url)
        }
        return saved
    } catch {
        Log.app.error("Failed to preserve unsaved setup audio: \(error.localizedDescription)")
        return false
    }
}

actor RealtimeVoiceAccumulator {
    private var finalText: String = ""
    private var provisionalText: String = ""

    func process(tokens: [RealtimeToken]) {
        var latestProvisionalText = ""
        var didReceiveFinalToken = false

        for token in tokens where !token.text.isEmpty {
            if token.isFinal {
                finalText += token.text
                didReceiveFinalToken = true
            } else {
                latestProvisionalText += token.text
            }
        }

        if !latestProvisionalText.isEmpty {
            provisionalText = latestProvisionalText
        } else if didReceiveFinalToken {
            provisionalText = ""
        }
    }

    func markSegmentBoundary() {
        // No-op: pause-based formatting removed
    }

    func bestText(includeProvisional: Bool = true) -> String {
        let text = includeProvisional ? finalText + provisionalText : finalText
        return text.trimmingCharacters(in: .whitespacesAndNewlines)
    }
}

// MARK: - Recording Actions

extension AppDelegate {
    private var voiceTranscriptionProvider: TranscriptionProvider {
        OnboardingManager.shared.dictationProvider(
            configuredProvider: routedProvider(for: .dictation),
            isAuthenticated: AuthService.shared.isLoggedIn
        )
    }

    @objc func toggleRecording() {
        let recordingState = appState.recordingState
        // Start paths decide on fresh readiness (MEET-2). Stop keeps what the start read: one Keychain read of
        // key presence per recording (DICT-3); a key changed in Settings drops the answers at once anyway.
        if recordingState != .recording { EngineReadinessCache.shared.invalidate() }
        Log.app.info("toggleRecording called, current state: \(recordingState)")
        voicePipelineTask?.cancel()
        voicePipelineTask = Task {
            await self.performToggleRecording()
        }
    }

    func performToggleRecording() async {
        let recordingState = appState.recordingState
        Log.app.info("performToggleRecording: state = \(recordingState)")
        switch recordingState {
        case .idle:
            Log.app.info("State is idle, starting recording...")
            await startRecording()
        case .recording:
            Log.app.info("State is recording, stopping recording...")
            await stopRecording()
        case .processing:
            Log.app.info("State is processing, canceling...")
            await cancelRecording(cancelTask: false)
        default:
            Log.app.info("State is \(recordingState), ignoring toggle")
        }
    }

    func cancelRecording(cancelTask: Bool = true, forceDiscardAudio: Bool = false) async {
        Log.app.info("cancelRecording: BEGIN")
        // Before the async cleanup below, while the panel still reads as recording.
        DictationOverlayController.shared.cancelOutputPreview()

        // Cancel any in-flight pipeline task (skip when called from within the task itself)
        if cancelTask {
            voicePipelineTask?.cancel()
        }
        voicePipelineTask = nil
        voiceStopRequestedDuringStart = false

        let recordingStartTime = appState.recordingStartTime
        let stopTime = Date()

        // Stop audio level piping
        audioLevelCancellable?.cancel()
        audioLevelCancellable = nil

        // Stop realtime transcription session (if active)
        await cancelDictationEngineSwitch()
        _ = await stopVoiceRealtimeSession(finalize: false)

        // Deactivate escape cancel handler
        EscapeCancelService.shared.deactivate()
        ForceSubmitService.shared.deactivate()
        ForceSubmitService.shared.disarm()

        if !forceDiscardAudio, SettingsStorage.shared.escapeCancelSaveAudio, audioRecorder.isRecording {
            do {
                let sourceDevice = audioRecorder.currentRecordingDeviceInfo
                let audioData = try await audioRecorder.stopRecording()
                let duration = recordingStartTime.map { stopTime.timeIntervalSince($0) } ?? 0
                RecordingsLibraryStorage.shared.saveRecording(
                    audioData: audioData,
                    type: .voice,
                    duration: duration,
                    sourceDevice: sourceDevice
                )
                Log.app.info("cancelRecording: audio saved after cancel")
            } catch {
                Log.app.warning("cancelRecording: failed to save audio on cancel - \(error.localizedDescription)")
                audioRecorder.cancelRecording()
            }
        } else {
            // Cancel audio recorder without persisting
            audioRecorder.cancelRecording()
        }

        // End App Nap prevention
        if let token = recordingActivityToken {
            ProcessInfo.processInfo.endActivity(token)
            recordingActivityToken = nil
        }

        // Clear recovery state
        RecoveryStateManager.shared.clearState()

        // Reset push-to-talk hands-free mode if active
        pushToTalkService.resetHandsFreeMode()

        // Reset state to idle
        await MainActor.run {
            appState.recordingState = .idle
            appState.recordingStartTime = nil
            appState.deviceFallbackWarning = nil
            handleRecordingStateChange(.idle)
        }

        Log.app.info("cancelRecording: END")
    }

    func startRecordingIfIdle() async {
        guard appState.recordingState == .idle else {
            Log.app.info("startRecordingIfIdle: Not idle, ignoring")
            return
        }
        await startRecording()
    }

    func stopRecordingIfRecording() async {
        let isStarting = isStartingVoiceRecording
            || (appState.recordingState == .processing && appState.recordingStartTime == nil)
        if isStarting {
            Log.app.info("stopRecordingIfRecording: Start in flight, stopping once recording begins")
            voiceStopRequestedDuringStart = true
            return
        }
        guard appState.recordingState == .recording else {
            Log.app.info("stopRecordingIfRecording: Not recording, ignoring")
            return
        }
        await stopRecording()
    }

    /// Runs a stop that was requested while the start was still in flight.
    @discardableResult
    func honorVoiceStopRequestedDuringStart(stop: (() async -> Void)? = nil) async -> Bool {
        guard voiceStopRequestedDuringStart else { return false }
        voiceStopRequestedDuringStart = false
        if let stop {
            await stop()
        } else {
            await stopRecordingIfRecording()
        }
        return true
    }

    /// Copies (and optionally pastes) a finished dictation, unless the user
    /// canceled while it was processing.
    func deliverVoiceTranscript(
        _ text: String,
        autoPaste: Bool,
        copy: (String) -> Void,
        paste: () async throws -> Void
    ) async -> Bool {
        let processingState = appState.recordingState
        guard processingState == .processing, !Task.isCancelled else {
            Log.app.warning("stopRecording: state changed during processing (now \(processingState)), dropping result")
            return false
        }
        // The clipboard history gets one "Dictated" entry, not a copy made by the user.
        let history = ClipboardHistoryService.shared
        history.withoutCapture { copy(text) }
        Log.app.info("stopRecording: Text copied to clipboard")

        guard autoPaste else {
            history.recordDelivery(text, origin: .dictated, pasted: false)
            ForceSubmitService.shared.disarm()
            return true
        }
        Log.app.info("stopRecording: Auto-pasting")
        var pasted = false
        defer { history.recordDelivery(text, origin: .dictated, pasted: pasted) }
        do {
            try await paste()
            pasted = true
            await submitAfterPasteIfRequested(hasText: !text.isEmpty)
        } catch ClipboardError.accessibilityNotGranted {
            ForceSubmitService.shared.disarm()
            Log.app.warning("stopRecording: Accessibility permission needed")
            PermissionManager.shared.showPermissionAlert(for: .accessibility)
        } catch {
            ForceSubmitService.shared.disarm()
            Log.app.error("stopRecording: Paste failed - \(error.localizedDescription)")
        }
        return true
    }

    /// Force submit: after a successful paste, sends Command-Return to the frontmost app.
    /// Call only after the paste succeeded; consumes the armed flag either way.
    func submitAfterPasteIfRequested(hasText: Bool) async {
        let armed = ForceSubmitService.shared.consumeArmed()
        guard ForceSubmitPolicy.shouldSubmit(
            armed: armed,
            autoPaste: SettingsStorage.shared.autoPaste,
            hasText: hasText,
            pasteSucceeded: true
        ) else { return }
        do {
            try await clipboardService.sendShortcut(
                keyCode: ForceSubmitPolicy.submitKeyCode,
                flags: ForceSubmitPolicy.submitFlags
            )
            Log.app.info("Force submit: key combination sent")
        } catch {
            Log.app.warning("Force submit failed - \(error.localizedDescription)")
        }
    }

    func startRecording() async {
        // Start paths decide on fresh readiness (MEET-2).
        EngineReadinessCache.shared.invalidate()
        voiceStopRequestedDuringStart = false
        isStartingVoiceRecording = true
        await beginVoiceRecording()
        isStartingVoiceRecording = false
        await honorVoiceStopRequestedDuringStart()
    }

    private func beginVoiceRecording() async {
        Log.app.info("startRecording: BEGIN")

        guard canStartRecording(kind: .voice) else {
            Log.app.info("startRecording: blocked by another active recording mode")
            return
        }

        // Pre-warm the auth token so a needed refresh overlaps audio setup
        // instead of sitting inside the realtime connect.
        Task { _ = await AuthService.shared.getAccessToken() }

        // Request microphone permission on-demand
        let micGranted = await PermissionManager.shared.ensureMicrophonePermission(context: .dictation)
        appState.microphonePermissionGranted = micGranted

        guard micGranted else {
            Log.app.warning("startRecording: Microphone permission not granted")
            await MainActor.run {
                appState.errorMessage = String(localized: "Microphone access required")
                appState.recordingState = .error
                handleRecordingStateChange(.error)
            }
            return
        }

        // Cloud limit known to be used up: this recording runs on the engine on this Mac (shown at the top).
        let cloudLimit = routeAroundUsedUpCloud(job: .dictation)

        if let message = onDeviceEngineStartError(for: .dictation) {
            await MainActor.run {
                appState.errorMessage = message
                appState.recordingState = .error
                handleRecordingStateChange(.error)
            }
            return
        }

        // Provider-specific validation
        switch voiceTranscriptionProvider {
        case .cloud:
            Log.app.info("startRecording: Cloud provider selected")
        case .local:
            guard dictationUsesOwnEngine || WhisperModelManager.shared.selectedModel() != nil else {
                Log.app.warning("startRecording: No Whisper model selected")
                await MainActor.run {
                    appState.errorMessage = RunTimeRouting.noWhisperModelMessage(engine: modeRoute(for: .dictation).engine)
                    appState.recordingState = .error
                    handleRecordingStateChange(.error)
                }
                return
            }
            Log.app.info("startRecording: Whisper model ready")
            whisperTranscriptionService.beginRecordingHold()
        }

        // Resolve device (nil preference = System Default)
        if let preferredUID = appState.preferredDeviceUID,
           !audioDeviceManager.isDeviceAvailable(uid: preferredUID)
        {
            Log.app.warning("startRecording: Preferred device UID is unavailable: \(preferredUID)")
        }

        let (device, didFallback) = audioDeviceManager.resolveDevice(
            preferredUID: appState.preferredDeviceUID
        )
        if let device {
            Log.app.info(
                "startRecording: Device resolution result = \(device.name), transport=\(device.transportType.displayName), sampleRate=\(Int(device.sampleRate)), uid=\(device.uid)"
            )
        }
        if didFallback, let name = device?.name {
            Log.app.warning("startRecording: Preferred device unavailable, using \(name)")
            appState.deviceFallbackWarning = "Selected microphone unavailable. Using \(name)"
            if device?.isDefault == true {
                appState.preferredDeviceUID = nil
                Log.app.info("startRecording: Cleared stale preferred microphone UID and switched to System Default")
            }
        }
        guard let device else {
            Log.app.error("startRecording: No audio input devices available")
            appState.errorMessage = String(localized: "No microphone found. Please connect a microphone.")
            appState.recordingState = .error
            handleRecordingStateChange(.error)
            return
        }

        Log.app.info("startRecording: Setting state to recording")

        // Prevent App Nap during recording
        recordingActivityToken = ProcessInfo.processInfo.beginActivity(
            options: [.userInitiated, .idleSystemSleepDisabled],
            reason: "Voice recording in progress"
        )

        // Show processing state while initializing audio (before we confirm it works)
        await MainActor.run {
            appState.recordingState = .processing
            handleRecordingStateChange(.processing)
        }

        do {
            // Set up realtime callback BEFORE starting recorder (AudioRecorderService
            // snapshots onRealtimeAudioData at start time). WebSocket connects in background.
            setupVoiceRealtimeTranscriptionIfNeeded()
            installDictationEngineSwitch(job: .dictation, translateInto: nil)
            startDictationSilenceMonitor(job: .dictation, pushToTalk: pushToTalkService) { [weak self] in
                await self?.stopRecordingIfRecording()
            }

            Log.app.info("startRecording: Starting audio recording")
            _ = try await startAudioRecorderWithFallback(
                initialDevice: device,
                logPrefix: "startRecording"
            )
            Log.app.info("startRecording: Recording started successfully")

            // Only set recording state AFTER audio engine is confirmed working
            let recordingStateAfterStart = appState.recordingState
            guard recordingStateAfterStart == .processing else {
                Log.app.warning("startRecording: state changed during init (now \(recordingStateAfterStart)), aborting")
                audioRecorder.cancelRecording()
                _ = await stopVoiceRealtimeSession(finalize: false)
                if let token = recordingActivityToken {
                    ProcessInfo.processInfo.endActivity(token)
                    recordingActivityToken = nil
                }
                return
            }
            await MainActor.run {
                appState.recordingState = .recording
                appState.recordingStartTime = Date()
                recordDiagnostic(.recordingStarted, job: .dictation)
                handleRecordingStateChange(.recording)
                configureRecordingFeedbackOutput(native: .original, provider: voiceTranscriptionProvider)
                connectDictationEngineSwitchToPanel(job: .dictation)
                showCloudLimitNotice(cloudLimit)

                // Pipe audio level to the selected recording feedback surface.
                audioLevelCancellable = audioRecorder.$audioLevel
                    .removeDuplicates()
                    .sink { [weak self] level in
                        self?.updateRecordingFeedbackAudioLevel(level, mode: .voice)
                    }
            }

            wireDeviceLostNotification()

            // Activate escape cancel handler
            await MainActor.run {
                setupEscapeCancelHandler()
                setupForceSubmitHandler()
            }
        } catch is CancellationError {
            // Canceled while the engine was initializing; the canceller owns the state.
            Log.app.info("startRecording: canceled during audio initialization")
            _ = await stopVoiceRealtimeSession(finalize: false)
            if let token = recordingActivityToken {
                ProcessInfo.processInfo.endActivity(token)
                recordingActivityToken = nil
            }
            return
        } catch let error as AudioTimeoutError {
            // Audio hardware timed out - likely coreaudiod is unresponsive or device is unavailable
            Log.app.error("startRecording: TIMEOUT - \(error.localizedDescription)")

            _ = await stopVoiceRealtimeSession(finalize: false)

            // End App Nap prevention
            if let token = recordingActivityToken {
                ProcessInfo.processInfo.endActivity(token)
                recordingActivityToken = nil
            }

            // Show specific error message for timeout
            await MainActor.run {
                reportFailure(error, job: .dictation)
                appState.errorMessage = error.localizedDescription
                appState.recordingState = .error
                appState.recordingStartTime = nil
                handleRecordingStateChange(.error)
            }

            return
        } catch {
            // Handle any other errors during recording start
            Log.app.error("startRecording: ERROR - \(error.localizedDescription)")

            _ = await stopVoiceRealtimeSession(finalize: false)

            // End App Nap prevention
            if let token = recordingActivityToken {
                ProcessInfo.processInfo.endActivity(token)
                recordingActivityToken = nil
            }

            await MainActor.run {
                reportFailure(error, job: .dictation)
                appState.errorMessage = error.localizedDescription
                appState.recordingState = .error
                appState.recordingStartTime = nil
                handleRecordingStateChange(.error)
            }
            return
        }

        // Save recovery state in case of crash
        if let path = audioRecorder.currentRecordingPath {
            let state = RecoveryState(
                tempFilePath: path,
                startTime: Date(),
                recordingType: .voice
            )
            RecoveryStateManager.shared.saveState(state)
        }
    }

    func stopRecording() async {
        Log.app.info("stopRecording: BEGIN")
        // Paste only into the app that was in front when the person pressed Stop.
        let pasteTargetPID = NSWorkspace.shared.frontmostApplication?.processIdentifier
        let sessionRequestId = realtimeRequestId(for: .dictation)
        recordDiagnostic(.recordingStopped, job: .dictation, requestId: sessionRequestId)

        // Stop audio level piping
        audioLevelCancellable?.cancel()
        audioLevelCancellable = nil

        // Deactivate escape cancel handler
        EscapeCancelService.shared.deactivate()
        ForceSubmitService.shared.deactivate()

        // Capture recording start time for duration calculation
        let recordingStartTime = appState.recordingStartTime

        // Capture stop time immediately for accurate duration
        let stopTime = Date()

        await MainActor.run {
            appState.recordingState = .processing
            handleRecordingStateChange(.processing)
        }

        // Ensure App Nap prevention is always cleaned up
        defer {
            if let token = recordingActivityToken {
                ProcessInfo.processInfo.endActivity(token)
                recordingActivityToken = nil
            }
        }

        // Capture audio data first so it's available in both success and error paths
        var capturedAudioData: Data?
        var originalWAVData: Data?
        let recordingId = UUID()
        let sourceDevice = audioRecorder.currentRecordingDeviceInfo
        let realtimeStopTask = Task { @MainActor in
            await self.stopDictationEngines(translating: false)
        }

        do {
            Log.app.info("stopRecording: Stopping audio recorder")
            let audioData = try await audioRecorder.stopRecording()
            Log.app.info("stopRecording: Got audio data, size = \(audioData.count) bytes")

            // Preserve original capture bytes for fallback paths that should avoid any storage-time conversion
            originalWAVData = audioData
            capturedAudioData = audioData

            var realtimeResult = await realtimeStopTask.value
            // A recording that changed engine keeps audio local and skips server cleanup if any part did.
            let ownEngine = dictationUsesOwnEngine || dictationSwitchUsedOwnEngine
            if let combined = await dictationSwitchResult(audioData: audioData, start: realtimeResult, translateInto: nil) {
                realtimeResult = combined
            }
            dictationEngineSwitch = nil
            let switchedText: String?
            let producedOutput: DictationOutput
            if let voiceCommand = await voiceTranslationCommand(in: realtimeResult.text) {
                let commandResult = await voiceCommandOutputText(voiceCommand)
                switchedText = commandResult.text
                producedOutput = commandResult.output
            } else {
                let output = await selectedRecordingFeedbackOutput()
                switchedText = try await switchedOutputText(
                    output,
                    native: .original,
                    nativeText: realtimeResult.text,
                    originalText: realtimeResult.text,
                    audioData: audioData,
                    languageHints: SettingsStorage.shared.speechLanguageHints,
                    allowAudioUpload: !ownEngine
                )
                producedOutput = switchedText == nil ? .original : output
            }
            let rawText: String
            var transcriptSegments: [TimedTranscriptSegment]?
            var cleanedByServer = false
            if let switchedText {
                rawText = switchedText
            } else if !realtimeResult.text.isEmpty {
                rawText = realtimeResult.text
                Log.app.info("stopRecording: Using realtime transcription (\(rawText.count) chars)")
            } else if dictationUsesOwnEngine {
                rawText = try await transcribeWithOwnEngine(job: .dictation, audioData: audioData)
                Log.app.info("stopRecording: own-engine batch transcription (\(rawText.count) chars)")
            } else if voiceTranscriptionProvider == .local {
                // Local Whisper — use original capture data, not the storage-compressed variant
                let transcript = try await whisperTranscriptionService.transcribeDetailed(audioData: audioData)
                rawText = transcript.text
                transcriptSegments = transcript.segments
                Log.app.info("stopRecording: Local Whisper transcription (\(rawText.count) chars)")
            } else {
                rawText = try await transcriptionService.transcribe(
                    audioData: audioData, language: nil, fillerWords: SettingsStorage.shared.fillerWords
                )
                cleanedByServer = true
                Log.app.info("stopRecording: HTTP cloud transcription (\(rawText.count) chars)")
            }
            let cleanedRawText: String = if switchedText == nil, !realtimeResult.text.isEmpty {
                await cleanRealtimeResultText(
                    rawText,
                    realtimeResult: realtimeResult,
                    logPrefix: "Dictation",
                    serverCleanup: !ownEngine
                )
            } else if cleanedByServer {
                // POST /transcriptions already removed stutters and filler words; only the local lexicon is left.
                TranscriptCleanupService.shared.localLexiconPostprocess(rawText)
            } else {
                await TranscriptCleanupService.shared.clean(
                    rawText,
                    fillerWords: SettingsStorage.shared.fillerWords,
                    serverCleanup: !ownEngine
                )
            }
            // Soniox v6 leaves spoken punctuation ("period", «новий рядок») to the app: Diduny Cloud dictation only.
            let commandedText = producedOutput == .original && !ownEngine && voiceTranscriptionProvider == .cloud
                ? SpokenCommandProcessor.apply(cleanedRawText) : cleanedRawText
            let dictated = try requireNonemptyVoiceDictation(
                ClipboardService.preparedMessageText(commandedText)
            )
            Log.app.info("stopRecording: Transcription received (\(dictated.count) chars)")
            // Settings > Styles > Style after dictation; the dictated text itself when no style is set.
            let text = await RewriteService.applyDictationStyle(to: dictated)

            guard await deliverVoiceTranscript(
                text,
                autoPaste: SettingsStorage.shared.autoPaste,
                copy: { self.clipboardService.copy(text: $0, behavior: .raw, transient: true) },
                paste: { try await self.clipboardService.paste(expectedProcessIdentifier: pasteTargetPID) }
            ) else { return }

            let processingState = appState.recordingState
            guard processingState == .processing else {
                Log.app
                    .warning(
                        "stopRecording: state changed during processing (now \(processingState)), dropping result"
                    )
                return
            }
            // Save to recordings library (uses compressed data if available)
            let duration = recordingStartTime.map { stopTime.timeIntervalSince($0) } ?? 0
            let compressedData = await AudioCompressionService.compressToFLAC(audioData: audioData)
            capturedAudioData = compressedData
            let provider = voiceTranscriptionProvider
            Task { await AnalyticsService.shared.record(
                duration: duration,
                mode: provider.rawValue,
                scenario: "dictation",
                engine: analyticsEngine(for: .dictation)
            ) }
            let shouldCompleteSetup = !OnboardingManager.shared.hasCompletedOnboarding
            let savedRecordingID = RecordingsLibraryStorage.shared.saveRecording(
                id: recordingId,
                audioData: compressedData,
                type: producedOutput == .original ? .voice : .translation,
                duration: duration,
                transcriptionText: text,
                sourceDevice: sourceDevice,
                translationTargetLanguageCode: producedOutput.targetLanguage,
                transcriptSegments: transcriptSegments?.isEmpty == false ? transcriptSegments : nil,
                forceSave: shouldCompleteSetup
            )
            let recoveryPreserved = if shouldCompleteSetup, savedRecordingID == nil {
                preserveVoiceRecovery(
                    audioData: originalWAVData ?? audioData,
                    startTime: recordingStartTime ?? Date()
                )
            } else {
                false
            }
            try requireSavedSetupRecording(
                savedRecordingID,
                required: shouldCompleteSetup,
                recoveryPreserved: recoveryPreserved
            )
            OnboardingManager.shared.didSaveSuccessfulDictation(
                recordingID: savedRecordingID,
                text: text,
                requiredPermissionsGranted: PermissionManager.shared.status.microphone
                    && PermissionManager.shared.status.accessibility
            )

            await MainActor.run {
                appState.lastTranscription = text
                appState.isEmptyTranscription = false
                appState.deviceFallbackWarning = nil
                appState.recordingState = .success
                appState.recordingStartTime = nil
                handleRecordingStateChange(.success)
            }
            Log.app.info("stopRecording: SUCCESS")
            recordDiagnostic(.transcriptionSucceeded, job: .dictation, requestId: sessionRequestId)

            if SettingsStorage.shared.playSoundOnCompletion {
                Log.app.info("stopRecording: Playing sound")
                CompletionSound.play()
            }

            RecoveryStateManager.shared.clearState()

        } catch let error as VoiceDictationPersistenceError {
            _ = await realtimeStopTask.value
            Log.app.error("stopRecording: \(error.localizedDescription)")
            await MainActor.run {
                reportFailure(error, job: .dictation, requestId: sessionRequestId)
                appState.errorMessage = error.localizedDescription
                appState.isEmptyTranscription = false
                appState.deviceFallbackWarning = nil
                appState.recordingState = .error
                appState.recordingStartTime = nil
                handleRecordingStateChange(.error)
            }
        } catch is CancellationError {
            _ = await realtimeStopTask.value
            Log.app.info("stopRecording: Cancelled")
            await MainActor.run {
                appState.recordingState = .idle
                appState.recordingStartTime = nil
                appState.deviceFallbackWarning = nil
                handleRecordingStateChange(.idle)
            }
            return
        } catch let limitError as TranscriptionError where limitError.isUsageLimitExceeded {
            _ = await realtimeStopTask.value
            Log.app.warning("stopRecording: Usage limit exceeded, attempting Whisper fallback")

            // Try falling back to local Whisper model using the original capture bytes
            if let wavData = originalWAVData, let standIn = cloudLimitStandIn() {
                showRecordingFeedbackInfo(
                    message: "Cloud limit reached. Switching to local model.",
                    mode: .voice,
                    duration: 2.0
                )
                do {
                    // Whisper keeps its timed segments; Parakeet and Apple give the text.
                    let transcript = standIn == .whisper
                        ? try await whisperTranscriptionService.transcribeDetailed(audioData: wavData)
                        : GeneratedTranscript(text: try await transcribeSwitchPart(standIn, audio: wavData, translating: false))
                    let text = try requireNonemptyVoiceDictation(ClipboardService.preparedMessageText(transcript.text))
                    Log.app.info("stopRecording: \(standIn.rawValue, privacy: .public) fallback succeeded (\(text.count) chars)")
                    let history = ClipboardHistoryService.shared
                    history.withoutCapture { clipboardService.copy(text: text, behavior: .cleaned, transient: true) }
                    var pasted = false
                    if SettingsStorage.shared.autoPaste {
                        do {
                            try await clipboardService.paste(expectedProcessIdentifier: pasteTargetPID)
                            pasted = true
                            await submitAfterPasteIfRequested(hasText: !text.isEmpty)
                        } catch ClipboardError.accessibilityNotGranted {
                            Log.app.warning("stopRecording: Accessibility permission needed during Whisper fallback")
                            PermissionManager.shared.showPermissionAlert(for: .accessibility)
                        } catch {
                            Log.app
                                .error("stopRecording: Whisper fallback paste failed - \(error.localizedDescription)")
                        }
                    }
                    history.recordDelivery(text, origin: .dictated, pasted: pasted)
                    guard appState.recordingState == .processing else { return }
                    await MainActor.run {
                        appState.lastTranscription = text
                        appState.isEmptyTranscription = false
                        appState.deviceFallbackWarning = nil
                        appState.recordingState = .success
                        appState.recordingStartTime = nil
                        handleRecordingStateChange(.success)
                    }
                    let duration = recordingStartTime.map { stopTime.timeIntervalSince($0) } ?? 0
                    if let audioData = capturedAudioData {
                        RecordingsLibraryStorage.shared.saveRecording(
                            id: recordingId, audioData: audioData, type: .voice,
                            duration: duration, transcriptionText: text,
                            sourceDevice: sourceDevice,
                            transcriptSegments: transcript.segments.isEmpty ? nil : transcript.segments
                        )
                    }
                    RecoveryStateManager.shared.clearState()
                    Task { await UsageService.shared.refresh() }
                } catch {
                    Log.app.error("stopRecording: Whisper fallback also failed - \(error.localizedDescription)")
                    guard appState.recordingState == .processing else { return }
                    await MainActor.run {
                        appState.errorMessage = limitError.localizedDescription
                        appState.isEmptyTranscription = false
                        appState.deviceFallbackWarning = nil
                        appState.recordingState = .error
                        appState.recordingStartTime = nil
                        handleRecordingStateChange(.error)
                    }
                }
            } else {
                // No local model available
                if let audioData = capturedAudioData {
                    let duration = recordingStartTime.map { stopTime.timeIntervalSince($0) } ?? 0
                    RecordingsLibraryStorage.shared.saveRecording(
                        id: recordingId, audioData: audioData, type: .voice, duration: duration,
                        sourceDevice: sourceDevice
                    )
                    RecoveryStateManager.shared.clearState()
                }
                guard appState.recordingState == .processing else { return }
                await MainActor.run {
                    appState
                        .errorMessage =
                        String(localized: "Cloud limit reached. Download a local model in Settings to continue.")
                    appState.isEmptyTranscription = false
                    appState.deviceFallbackWarning = nil
                    appState.recordingState = .error
                    appState.recordingStartTime = nil
                    handleRecordingStateChange(.error)
                }
            }
        } catch {
            _ = await realtimeStopTask.value
            Log.app.error("stopRecording: ERROR - \(error.localizedDescription)")
            let isEmptyTranscription: Bool = {
                guard case .emptyTranscription = error as? TranscriptionError else { return false }
                return true
            }()

            if isEmptyTranscription {
                RecoveryStateManager.shared.clearState()
                await MainActor.run {
                    appState.errorMessage = nil
                    appState.isEmptyTranscription = true
                    appState.deviceFallbackWarning = nil
                    appState.recordingState = .idle
                    appState.recordingStartTime = nil
                    handleRecordingStateChange(.idle)
                }
                showRecordingFeedbackInfo(
                    message: "No speech detected. Recording cancelled.",
                    mode: .voice,
                    duration: 2.5
                )
                Log.app.info("stopRecording: Empty recording cancelled without saving")
                return
            }

            if let audioData = capturedAudioData {
                let duration = recordingStartTime.map { stopTime.timeIntervalSince($0) } ?? 0
                RecordingsLibraryStorage.shared.saveRecording(
                    id: recordingId,
                    audioData: audioData,
                    type: .voice,
                    duration: duration,
                    sourceDevice: sourceDevice
                )
                RecoveryStateManager.shared.clearState()
            }

            let processingState = appState.recordingState
            guard processingState == .processing else {
                Log.app
                    .warning(
                        "stopRecording: state changed during processing (now \(processingState)), dropping error"
                    )
                return
            }
            await MainActor.run {
                reportFailure(error, job: .dictation, requestId: sessionRequestId)
                appState.errorMessage = error.localizedDescription
                appState.isEmptyTranscription = isEmptyTranscription
                appState.deviceFallbackWarning = nil
                appState.recordingState = .error
                appState.recordingStartTime = nil
                handleRecordingStateChange(.error)
            }
        }

        Log.app.info("stopRecording: END")
    }

    // MARK: - Realtime Transcription (WebSocket)

    private func setupVoiceRealtimeTranscriptionIfNeeded() {
        let onNoSpeech: () -> Void = { [weak self] in
            Task { @MainActor [weak self] in
                guard let self, appState.recordingState == .recording else { return }
                await cancelRecording(forceDiscardAudio: true)
                showRecordingFeedbackInfo(
                    message: "No speech detected. Recording cancelled.",
                    mode: .voice,
                    duration: 2.5
                )
            }
        }

        dictationRealtimeService = nil
        localVoiceStreamingFeed?.finish()
        localVoiceStreamingFeed = nil
        if onDeviceSelection(for: .dictation) == STTProviderID.appleSpeech {
            // Apple: live text while speaking; its final text is pasted on Stop.
            dictationRealtimeService = AppleLiveTranscriptionService()
        } else if onDeviceSelection(for: .dictation) != nil {
            // Parakeet: no live stream (like Handy); the whole capture is transcribed on Stop in ~0.1 s per 10 s.
            holdAndPreloadParakeetIfReady(for: .dictation)
            audioRecorder.onRealtimeAudioData = speechGatedAudioDelivery(deliver: { _ in }, onNoSpeech: onNoSpeech)
            localVoiceStreamingService = nil
            voiceRealtimeSessionEnabled = false
            voiceRealtimeAccumulator = nil
            return
        }
        if dictationRealtimeService != nil {
            // On-device live engine set above.
        } else if let plan = elevenLabsDictationPlan {
            guard plan.mode == .live, let key = ProviderKeyStore.shared.key(for: STTProviderID.elevenLabs) else {
                // After-Stop model: no live stream; the batch request runs on Stop.
                audioRecorder.onRealtimeAudioData = speechGatedAudioDelivery(deliver: { _ in }, onNoSpeech: onNoSpeech)
                localVoiceStreamingService = nil
                voiceRealtimeSessionEnabled = false
                voiceRealtimeAccumulator = nil
                return
            }
            dictationRealtimeService = ElevenLabsRealtimeService(apiKey: key)
        } else if voiceTranscriptionProvider == .local {
            // The notch shows no live transcript — skip the local streaming
            // preview entirely so Whisper doesn't transcribe for a UI that
            // never renders it. Speech gating still runs for no-speech cancel.
            guard SettingsStorage.shared.recordingFeedbackSurface == .compactPanel else {
                audioRecorder.onRealtimeAudioData = speechGatedAudioDelivery(
                    deliver: { _ in },
                    onNoSpeech: onNoSpeech
                )
                localVoiceStreamingService = nil
                voiceRealtimeSessionEnabled = false
                voiceRealtimeAccumulator = nil
                return
            }
            let whisper = whisperTranscriptionService
            let stream = LocalWhisperStreamingService(
                transcribe: { samples in
                    try await whisper.transcribeRawSamples(samples)
                },
                onText: { [weak self] text in
                    await self?.updateRecordingFeedbackTokens(
                        [RealtimeToken(text: text, isFinal: false)],
                        mode: .voice
                    )
                },
                onError: { [weak self] error in
                    Log.whisper.warning("Local live preview failed: \(error.localizedDescription)")
                    await self?.updateRecordingFeedbackConnectionStatus(
                        .failed("Live preview unavailable"),
                        mode: .voice
                    )
                }
            )

            localVoiceStreamingService = stream
            // One ordered consumer instead of one Task per chunk; a stalled preview drops its oldest audio (D-2).
            let feed = OrderedAudioFeed { [weak stream] pcmData in
                await stream?.appendPCM16(pcmData)
            }
            localVoiceStreamingFeed = feed
            audioRecorder.onRealtimeAudioData = speechGatedAudioDelivery(
                deliver: { pcmData in
                    feed.yield(pcmData)
                },
                onNoSpeech: onNoSpeech
            )
            voiceRealtimeSessionEnabled = false
            voiceRealtimeAccumulator = nil
            updateRecordingFeedbackConnectionStatus(.connected, mode: .voice)
            return
        }

        localVoiceStreamingService = nil
        let accumulator = RealtimeVoiceAccumulator()
        voiceRealtimeAccumulator = accumulator

        let rtService = dictationRealtimeService ?? realtimeTranscriptionService
        audioRecorder.onRealtimeAudioData = speechGatedAudioDelivery(
            deliver: { [weak rtService] pcmData in
                rtService?.sendAudioData(pcmData)
            },
            onNoSpeech: onNoSpeech
        )

        // The accumulator (correctness path) processes every batch off-main;
        // only the overlay UI update is coalesced to ≤10Hz.
        let overlayCoalescer = RealtimeTokenCoalescer { [weak self] events in
            for case let .tokens(tokens) in events {
                self?.updateRecordingFeedbackTokens(tokens, mode: .voice)
            }
        }
        // The closure owns the coalescer (strong capture); it dies with the
        // callback when stopVoiceRealtimeSession nils onTokensReceived.
        rtService.onTokensReceived = { [weak accumulator] tokens in
            if let accumulator {
                Task {
                    await accumulator.process(tokens: tokens)
                }
            }
            overlayCoalescer.add(tokens)
        }

        let connectionStatusHandler: (RealtimeConnectionStatus) -> Void = { [weak self] status in
            Log.transcription.info("Dictation RT status: \(String(describing: status))")
            Task { @MainActor in
                self?.updateRecordingFeedbackConnectionStatus(status, mode: .voice)
            }
        }

        rtService.onSegmentBoundary = { [weak accumulator] _ in
            guard let accumulator else { return }
            Task {
                await accumulator.markSegmentBoundary()
            }
        }

        let errorHandler: (Error) -> Void = { [weak self] error in
            Log.transcription.error("Dictation RT error: \(error.localizedDescription)")
            Task { @MainActor in
                self?.updateRecordingFeedbackConnectionStatus(.failed(error.localizedDescription), mode: .voice)
                if case .usageLimitExceeded = error as? RealtimeTranscriptionError { self?.switchDictationAwayFromUsedUpCloud() }
            }
        }
        rtService.setConnectionHandlers(
            onError: errorHandler,
            onConnectionStatusChanged: connectionStatusHandler
        )

        voiceRealtimeConnectionError = nil

        // Connect WebSocket in background — don't block recording start.
        // The token ties the result to this recording; Stop/next start invalidates it.
        let connectToken = UUID()
        voiceRealtimeConnectToken = connectToken
        voiceRealtimeConnectTask?.cancel()
        voiceRealtimeConnectTask = Task {
            do {
                let languageHints = SettingsStorage.shared.speechLanguageHints
                // Ask the proxy to push cleaned text with `finished`: saves the cleanup round trip.
                if !self.dictationUsesOwnEngine, let cloud = rtService as? CloudRealtimeService {
                    cloud.nextSessionCleanupFillerWords = SettingsStorage.shared.fillerWords
                }

                try await rtService.connect(
                    languageHints: languageHints,
                    strictLanguageHints: !languageHints.isEmpty,
                    audioConfig: .defaultPCM16kMono,
                    enableSpeakerDiarization: false
                )

                let current = await MainActor.run {
                    guard self.voiceRealtimeConnectToken == connectToken else { return false }
                    self.voiceRealtimeSessionEnabled = true
                    self.updateRecordingFeedbackConnectionStatus(.connected, mode: .voice)
                    return true
                }
                guard current else {
                    // Stop came first. A per-recording service (Apple, ElevenLabs) is closed here; the shared cloud
                    // service is not, as the next recording may already use it (its own guards close it).
                    if rtService !== self.realtimeTranscriptionService { await rtService.disconnect() }
                    return
                }
                Log.transcription.info("Dictation RT connected")
            } catch {
                await MainActor.run {
                    guard self.voiceRealtimeConnectToken == connectToken else { return }
                    self.audioRecorder.onRealtimeAudioData = nil
                    self.voiceRealtimeSessionEnabled = false
                    self.voiceRealtimeAccumulator = nil
                    self.voiceRealtimeConnectionError = error.localizedDescription
                    self.updateRecordingFeedbackConnectionStatus(.failed(error.localizedDescription), mode: .voice)
                    if case .usageLimitExceeded = error as? RealtimeTranscriptionError { self.switchDictationAwayFromUsedUpCloud() }
                }
                Log.transcription.warning(
                    "Dictation RT connection failed: \(error.localizedDescription)"
                )
            }
        }
    }

    /// The recording keeps Parakeet loaded (and loads it now) so Stop does not wait for a load after an idle
    /// unload (MOD-1). Only a downloaded model: a preload never starts a download. Released in the state handlers.
    func holdAndPreloadParakeetIfReady(for job: STTJob) {
        guard onDeviceSelection(for: job) == STTProviderID.parakeet,
              OnDeviceEngines.engine(id: STTProviderID.parakeet) != nil
        else { return }
        ParakeetModelStore.unloader.beginHold()
        Task.detached(priority: .userInitiated) {
            do {
                _ = try await ParakeetModelStore.shared.loaded()
            } catch {
                Log.transcription.warning("Parakeet preload failed: \((error as NSError).domain, privacy: .public) \((error as NSError).code, privacy: .public)")
            }
        }
    }

    func speechGatedAudioDelivery(
        deliver: @escaping (Data) -> Void,
        onNoSpeech: @escaping () -> Void
    ) -> (Data) -> Void {
        let gate = RealtimeSpeechGate()
        return { pcmData in
            gate.append(pcmData).forEach(deliver)
            guard gate.consumeNoSpeechTimeout() else { return }
            onNoSpeech()
        }
    }

    func stopVoiceRealtimeSession(finalize: Bool) async -> RealtimeSessionStopResult {
        if !finalize {
            audioRecorder.onRealtimeAudioData = nil
        }

        if let localVoiceStreamingService {
            audioRecorder.onRealtimeAudioData = nil
            self.localVoiceStreamingService = nil
            localVoiceStreamingFeed?.finish()
            localVoiceStreamingFeed = nil
            await localVoiceStreamingService.stop()
            updateRecordingFeedbackConnectionStatus(.disconnected, mode: .voice)
            return .empty
        }

        let accumulator = voiceRealtimeAccumulator
        let wasEnabled = voiceRealtimeSessionEnabled
        let rtService = dictationRealtimeService ?? realtimeTranscriptionService

        defer {
            voiceRealtimeConnectToken = nil
            voiceRealtimeConnectTask?.cancel()
            voiceRealtimeConnectTask = nil
            audioRecorder.onRealtimeAudioData = nil
            voiceRealtimeSessionEnabled = false
            voiceRealtimeAccumulator = nil
            rtService.clearCallbacks()
        }

        guard wasEnabled else {
            // Stop beat the handshake (DICT-2): invalidate the connect first, then close the session, also the shared
            // cloud one, so a late proxy_ready leaves no live socket behind.
            // Only when this recording started a connect: paths without a live stream leave the service alone.
            let startedConnect = voiceRealtimeConnectToken != nil || voiceRealtimeConnectTask != nil
            voiceRealtimeConnectToken = nil
            voiceRealtimeConnectTask?.cancel()
            voiceRealtimeConnectTask = nil
            if startedConnect || dictationRealtimeService != nil { await rtService.disconnect() }
            return .empty
        }

        let preFinalizeText: String = if finalize {
            await accumulator?.bestText(includeProvisional: true) ?? ""
        } else {
            ""
        }
        let optimisticCleanupTask = finalize
            ? startOptimisticRealtimeCleanup(for: preFinalizeText, serverCleanup: !dictationUsesOwnEngine)
            : nil
        var finalizeResult: RealtimeFinalizeResult = .skipped
        if finalize {
            // The fixed control-message delay is gone; instead wait for the mic
            // buffer that was filling at Stop so the last words reach the socket.
            await audioRecorder.flushRealtimeAudio()
            finalizeResult = await rtService.finalize(profile: .dictationFast)
        }
        let serverCleanedText = finalize && finalizeResult.didReceiveFinishedSignal
            ? (rtService as? CloudRealtimeService)?.serverCleanedText
            : nil
        await rtService.disconnect()

        let text = await (accumulator?.bestText(includeProvisional: true) ?? "")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        let preFinalizeTrimmed = preFinalizeText.trimmingCharacters(in: .whitespacesAndNewlines)
        let textChangedAfterFinalize = text != preFinalizeTrimmed
        let optimisticCleanedText: String?

        if serverCleanedText != nil {
            optimisticCleanupTask?.cancel()
            optimisticCleanedText = nil
        } else if let optimisticCleanupTask, !textChangedAfterFinalize {
            optimisticCleanedText = await optimisticCleanupTask.value
        } else {
            optimisticCleanupTask?.cancel()
            optimisticCleanedText = nil
        }

        Log.transcription.info(
            "Dictation RT stop: finalizeProfile=\(finalizeResult.profileName), finished=\(finalizeResult.didReceiveFinishedSignal), timedOut=\(finalizeResult.timedOut), durationMs=\(finalizeResult.durationMs), tokensAfterFinalize=\(finalizeResult.tokensAfterFinalize), charsAfterFinalize=\(finalizeResult.charactersAfterFinalize), textChangedAfterFinalize=\(textChangedAfterFinalize), charsDelta=\(text.count - preFinalizeTrimmed.count), optimisticCleanupReused=\(optimisticCleanedText != nil), serverCleanedOnFinish=\(serverCleanedText != nil)"
        )

        var result = RealtimeSessionStopResult(
            text: text,
            preFinalizeText: preFinalizeTrimmed,
            optimisticCleanedText: optimisticCleanedText,
            finalizeResult: finalizeResult
        )
        result.serverCleanedText = serverCleanedText
        return result
    }

    func startOptimisticRealtimeCleanup(
        for rawText: String,
        timeoutInterval: TimeInterval = 1.0,
        serverCleanup: Bool = true
    ) -> Task<String, Never>? {
        guard !rawText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return nil
        }

        return Task {
            await TranscriptCleanupService.shared.clean(
                rawText,
                fillerWords: SettingsStorage.shared.fillerWords,
                timeoutInterval: timeoutInterval,
                serverCleanup: serverCleanup
            )
        }
    }

    func cleanRealtimeResultText(
        _ rawText: String,
        realtimeResult: RealtimeSessionStopResult,
        logPrefix: String,
        timeoutInterval: TimeInterval = 1.0,
        serverCleanup: Bool = true
    ) async -> String {
        if serverCleanup, let serverCleaned = realtimeResult.serverCleanedText,
           !serverCleaned.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            Log.app.info("[\(logPrefix)] Using cleaned text pushed with finish")
            return TranscriptCleanupService.shared.localLexiconPostprocess(serverCleaned)
        }
        if let optimisticCleanedText = realtimeResult.optimisticCleanedText,
           !realtimeResult.textChangedAfterFinalize
        {
            Log.app.info("[\(logPrefix)] Reusing optimistic cleanup result")
            return optimisticCleanedText
        }

        if realtimeResult.textChangedAfterFinalize {
            Log.app.info(
                "[\(logPrefix)] Finalize changed text; running one cleanup retry on final transcript"
            )
        }

        return await TranscriptCleanupService.shared.clean(
            rawText,
            fillerWords: SettingsStorage.shared.fillerWords,
            timeoutInterval: timeoutInterval,
            serverCleanup: serverCleanup
        )
    }

    // MARK: - Output Switching

    /// Offers the output picker for cloud sessions only: switching a local
    /// session would send its text to the cloud translation endpoint.
    func configureRecordingFeedbackOutput(native: DictationOutput, provider: TranscriptionProvider) {
        // 01 §4 item 3: Original, your languages, then all languages, whatever pairs are stored
        // (a fresh install has none, which hid the menu).
        let options = provider == .cloud
            ? DictationOutputMenu.outputs(yourLanguages: SettingsStorage.shared.yourLanguages)
            : []
        let listensForVoiceCommands = !options.isEmpty
            && SettingsStorage.shared.voiceTranslationCommandsEnabled
            && routedTranslationProvider == .cloud
        DictationOverlayController.shared.configureOutput(
            native: native,
            options: options,
            listensForVoiceCommands: listensForVoiceCommands
        )
    }

    func selectedRecordingFeedbackOutput() async -> DictationOutput {
        await MainActor.run { DictationOverlayController.shared.store.selectedOutput }
    }

    /// The spoken translation command in the final words, found again at Stop
    /// so it also applies when the live panel is not shown.
    func voiceTranslationCommand(in spokenText: String) async -> VoiceTranslationCommand? {
        await MainActor.run {
            let store = DictationOverlayController.shared.store
            guard store.listensForVoiceCommands else { return nil }
            let command = VoiceTranslationCommand.detect(
                in: spokenText,
                position: SettingsStorage.shared.voiceTranslationCommandPosition,
                languages: SettingsStorage.shared.voiceTranslationCommandLanguages
            )
            store.applyVoiceCommand(command)
            return command
        }
    }

    /// The words around a spoken command, translated to its language. When
    /// translation fails they are pasted as spoken, so the command itself
    /// never is.
    func voiceCommandOutputText(_ command: VoiceTranslationCommand) async -> (text: String, output: DictationOutput) {
        Log.app.info("Voice command switched output to \(command.targetLanguage)")
        guard !command.remainingText.isEmpty else { return ("", .original) }
        do {
            let text = try await TextTranslationClient.requestTranslation(
                sourceText: command.remainingText,
                sourceLanguage: "auto",
                targetLanguage: command.targetLanguage
            )
            return (text, command.output)
        } catch {
            Log.app.warning("Voice command translation failed, pasting spoken words: \(error.localizedDescription)")
            return (command.remainingText, .original)
        }
    }

    /// Text for an output picked mid-recording, or nil when the session's own
    /// result stands. Derives it from the spoken words; falls back to the
    /// recorded audio when there are none or text translation fails. If that
    /// fails too, returns nil so the session's own result is still pasted.
    func switchedOutputText(
        _ output: DictationOutput,
        native: DictationOutput,
        nativeText: String,
        originalText: String,
        audioData: Data,
        languageHints: [String],
        allowAudioUpload: Bool = true
    ) async throws -> String? {
        guard output != native else { return nil }
        Log.app.info("Output switched mid-recording to \(output.targetLanguage ?? "original")")

        switch output.plan(native: native, nativeText: nativeText, originalText: originalText) {
        case let .useAsIs(text):
            return text
        case let .translate(text, targetLanguage):
            do {
                return try await TextTranslationClient.requestTranslation(
                    sourceText: text,
                    sourceLanguage: "auto",
                    targetLanguage: targetLanguage
                )
            } catch {
                Log.app.warning("Text translation failed, translating audio: \(error.localizedDescription)")
            }
        case nil:
            break
        }

        try Task.checkCancellation()
        // Own engines (ElevenLabs key, on-device): audio never goes to Diduny Cloud.
        guard allowAudioUpload else { return nil }
        do {
            return switch output {
            case .original:
                try await transcriptionService.transcribe(audioData: audioData)
            case let .translation(targetLanguage):
                try await transcriptionService.translateAndTranscribe(
                    audioData: audioData,
                    targetLanguage: targetLanguage,
                    languageHints: languageHints
                )
            }
        } catch let error as CancellationError {
            throw error
        } catch {
            try Task.checkCancellation()
            Log.app.warning("Switched output failed, keeping session result: \(error.localizedDescription)")
            return nil
        }
    }

    // MARK: - Escape Cancel Handler

    private func setupEscapeCancelHandler() {
        let escapeService = EscapeCancelService.shared
        guard SettingsStorage.shared.escapeCancelEnabled else {
            escapeService.deactivate()
            return
        }

        escapeService.onProgressEscape = { [weak self] pressCount, _ in
            self?.showRecordingInfoDuringActiveRecording(
                message: SettingsStorage.shared.escapeCancelRepeatHint(afterPressCount: pressCount),
                mode: .voice,
                duration: 1.5
            )
        }

        // On second shortcut press (confirmed cancel): cancel recording
        escapeService.onCancel = { [weak self] keepAudio in
            Task { @MainActor in
                guard let self else { return }
                let shouldSaveAudio = keepAudio
                await self.cancelRecording()
                let message = shouldSaveAudio ? "Recording cancelled and saved" : "Recording cancelled"
                self.showRecordingFeedbackInfo(message: message, mode: .voice)
            }
        }

        escapeService.activate()
    }

    private func setupForceSubmitHandler() {
        ForceSubmitService.shared.activate { [weak self] in
            Task { @MainActor in await self?.stopRecordingIfRecording() }
        }
    }
}
