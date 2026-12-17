import AppKit
import Combine
import Foundation

actor RealtimeTranslationAccumulator {
    private let targetLanguage: String
    private var finalTranslatedText: String = ""
    private var provisionalTranslatedText: String = ""
    private var finalOriginalText: String = ""
    private var provisionalOriginalText: String = ""

    init(targetLanguage: String) {
        self.targetLanguage = targetLanguage
    }

    func process(tokens: [RealtimeToken]) {
        var latestProvisionalTranslatedText = ""
        var latestProvisionalOriginalText = ""
        for token in tokens where !token.text.isEmpty {
            let status = token.translationStatus?.lowercased()
            // Spoken words, kept so the output can switch mid-recording
            // without reconnecting the stream.
            if !token.isTranslationOutput {
                if token.isFinal {
                    finalOriginalText += token.text
                } else {
                    latestProvisionalOriginalText += token.text
                }
            }
            // Soniox does not translate speech already in the target language.
            // Keep those tokens alongside translations, in provider order.
            guard token.language == nil || token.language == targetLanguage,
                  status == "translation" || status == "none"
            else {
                continue
            }
            if token.isFinal {
                finalTranslatedText += token.text
            } else {
                latestProvisionalTranslatedText += token.text
            }
        }

        provisionalTranslatedText = latestProvisionalTranslatedText
        provisionalOriginalText = latestProvisionalOriginalText
    }

    func originalText() -> String {
        (finalOriginalText + provisionalOriginalText).trimmingCharacters(in: .whitespacesAndNewlines)
    }

    func markSegmentBoundary() {
        // No-op: pause-based formatting removed
    }

    func bestText(includeProvisional: Bool = true) -> String {
        let translatedText = includeProvisional
            ? finalTranslatedText + provisionalTranslatedText
            : finalTranslatedText
        return translatedText.trimmingCharacters(in: .whitespacesAndNewlines)
    }
}

// MARK: - Translation Recording

extension AppDelegate {
    @objc func toggleTranslationRecording() {
        let translationRecordingState = appState.translationRecordingState
        Log.app.info("toggleTranslationRecording called, current state: \(translationRecordingState)")

        translationPipelineTask?.cancel()
        translationPipelineTask = Task {
            await self.performToggleTranslationRecording()
        }
    }

    /// The target is one language from Settings > Modes > Translation "Into" (decision 2, T1-DI-06).
    func performToggleTranslationRecording() async {
        let translationRecordingState = appState.translationRecordingState
        switch translationRecordingState {
        case .idle:
            await startTranslationRecording()
        case .recording:
            await stopTranslationRecording()
        case .processing:
            Log.app.info("Translation state is processing, canceling...")
            await cancelTranslationRecording(cancelTask: false)
        default:
            Log.app.info("Translation state is \(translationRecordingState), ignoring toggle")
        }
    }

    func cancelTranslationRecording(cancelTask: Bool = true, forceDiscardAudio: Bool = false) async {
        Log.app.info("cancelTranslationRecording: BEGIN")
        // Before the async cleanup below, while the panel still reads as recording.
        DictationOverlayController.shared.cancelOutputPreview()

        // Cancel any in-flight pipeline task (skip when called from within the task itself)
        if cancelTask {
            translationPipelineTask?.cancel()
        }
        translationPipelineTask = nil

        let recordingStartTime = appState.translationRecordingStartTime
        let stopTime = Date()
        let targetLanguage = activeTranslationTargetLanguage
            ?? activeTranslationLanguagePair?.languageB
            ?? SettingsStorage.shared.voiceTranslationTargetLanguage

        // Stop audio level piping
        audioLevelCancellable?.cancel()
        audioLevelCancellable = nil

        // Stop realtime translation session (if active)
        await cancelDictationEngineSwitch()
        _ = await stopTranslationRealtimeSession(finalize: false)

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
                    type: .translation,
                    duration: duration,
                    sourceDevice: sourceDevice,
                    translationTargetLanguageCode: targetLanguage
                )
                Log.app.info("cancelTranslationRecording: audio saved after cancel")
            } catch {
                Log.app
                    .warning(
                        "cancelTranslationRecording: failed to save audio on cancel - \(error.localizedDescription)"
                    )
                audioRecorder.cancelRecording()
            }
        } else {
            // Cancel audio recorder without persisting
            audioRecorder.cancelRecording()
        }

        // End App Nap prevention
        if let token = translationActivityToken {
            ProcessInfo.processInfo.endActivity(token)
            translationActivityToken = nil
        }

        // Clear recovery state
        RecoveryStateManager.shared.clearState()

        // Reset push-to-talk hands-free mode if active
        translationPushToTalkService.resetHandsFreeMode()

        // Reset state to idle
        await MainActor.run {
            appState.translationRecordingState = .idle
            appState.translationRecordingStartTime = nil
            handleTranslationStateChange(.idle)
            activeTranslationLanguagePair = nil
            activeTranslationTargetLanguage = nil
        }

        Log.app.info("cancelTranslationRecording: END")
    }

    func startTranslationRecordingIfIdle() async {
        guard appState.translationRecordingState == .idle else {
            Log.app.info("startTranslationRecordingIfIdle: Not idle, ignoring")
            return
        }
        await startTranslationRecording()
    }

    func stopTranslationRecordingIfRecording() async {
        guard appState.translationRecordingState == .recording else {
            Log.app.info("stopTranslationRecordingIfRecording: Not recording, ignoring")
            return
        }
        await stopTranslationRecording()
    }

    /// `targetLanguage`: the Translate tile's "Translate into" for this recording; nil reads Settings.
    func startTranslationRecording(targetLanguage requestedTarget: String? = nil) async {
        // Start paths decide on fresh readiness (MEET-2).
        EngineReadinessCache.shared.invalidate()
        Log.app.info("startTranslationRecording: BEGIN")

        guard canStartRecording(kind: .translation) else {
            Log.app.info("startTranslationRecording: blocked by another active recording mode")
            return
        }

        let target = requestedTarget ?? SettingsStorage.shared.effectiveDictationTranslationTargetLanguage
        // Cloud limit known to be used up: Whisper translates into English itself; other targets need the Diduny
        // quota, so Start says so now instead of after the person has spoken.
        let cloudLimit = routeAroundUsedUpCloud(job: .dictationTranslation, translateInto: target)
        if cloudLimit == .noOfflineEngine {
            await MainActor.run {
                appState.errorMessage = String(localized: "Cloud limit used up. Translation needs Diduny Cloud: see the plans in Account.")
                appState.translationRecordingState = .error
                handleTranslationStateChange(.error)
            }
            return
        }

        if let message = onDeviceEngineStartError(for: .dictationTranslation) {
            await MainActor.run {
                appState.errorMessage = message
                appState.translationRecordingState = .error
                handleTranslationStateChange(.error)
            }
            return
        }

        // The pair only adds its languages to the speech hints; it does not set the target.
        let pair = SettingsStorage.shared.resolveTranslationLanguagePair()
        switch translationStartDecision(target: target) {
        case .notSelected:
            translationByokPlan = nil
        case let .run(plan):
            translationByokPlan = plan
        case let .translationUnavailable(signedIn):
            // AC 46: no silent fallback; plain ElevenLabs dictation stays available.
            translationByokPlan = nil
            await MainActor.run {
                appState.errorMessage = signedIn
                    ? String(localized: "Translation uses Diduny quota, which is used up. Upgrade to enable it. Transcription with your own provider still works.")
                    : String(localized: "Translation uses Diduny. Sign in to enable it. Transcription with your own provider still works.")
                appState.translationRecordingState = .error
                handleTranslationStateChange(.error)
            }
            return
        }
        // The target is never rewritten (bug 2): Whisper translates itself only into English, else Diduny does.
        let targetLanguage = target
        activeTranslationLanguagePair = pair
        activeTranslationTargetLanguage = targetLanguage

        // Request microphone permission on-demand
        let micGranted = await PermissionManager.shared.ensureMicrophonePermission(context: .translation)
        appState.microphonePermissionGranted = micGranted

        guard micGranted else {
            Log.app.warning("startTranslationRecording: Microphone permission not granted")
            await MainActor.run {
                appState.errorMessage = String(localized: "Microphone access required")
                appState.translationRecordingState = .error
                handleTranslationStateChange(.error)
                activeTranslationLanguagePair = nil
                activeTranslationTargetLanguage = nil
            }
            return
        }

        // Provider-specific validation for Local mode
        if translationByokPlan == nil, routedTranslationProvider == .local {
            guard let model = WhisperModelManager.shared.selectedModel() else {
                Log.app.warning("startTranslationRecording: No Whisper model selected")
                await MainActor.run {
                    appState.errorMessage = RunTimeRouting.noWhisperModelMessage(
                        engine: modeRoute(for: .dictationTranslation).engine
                    )
                    appState.translationRecordingState = .error
                    handleTranslationStateChange(.error)
                    activeTranslationLanguagePair = nil
                    activeTranslationTargetLanguage = nil
                }
                return
            }
            if model.isEnglishOnly {
                Log.app.warning("startTranslationRecording: English-only model cannot translate")
                await MainActor.run {
                    appState.errorMessage = WhisperError.modelDoesNotSupportTranslation.localizedDescription
                    appState.translationRecordingState = .error
                    handleTranslationStateChange(.error)
                    activeTranslationLanguagePair = nil
                    activeTranslationTargetLanguage = nil
                }
                return
            }
            // Signed out on Diduny Cloud: Whisper alone cannot reach this target; refuse at Start (7A).
            if RunTimeRouting.localTranslation(model: model.name, target: targetLanguage,
                                               signedIn: AuthService.hasStoredSession) == .signInNeeded {
                await MainActor.run {
                    appState.errorMessage = String(localized: "Translation uses Diduny. Sign in to enable it. Transcription with your own provider still works.")
                    appState.translationRecordingState = .error
                    handleTranslationStateChange(.error)
                    activeTranslationLanguagePair = nil
                    activeTranslationTargetLanguage = nil
                }
                return
            }
            whisperTranscriptionService.beginRecordingHold()
        }
        Log.app.info("startTranslationRecording: Provider ready, pair=\(pair.displayLabel)")
        translationRealtimeSessionEnabled = false

        // Resolve device (nil preference = System Default)
        let (device, didFallback) = audioDeviceManager.resolveDevice(
            preferredUID: appState.preferredDeviceUID
        )
        if didFallback, let name = device?.name {
            Log.app.warning("startTranslationRecording: Preferred device unavailable, using \(name)")
        }
        guard let device else {
            Log.app.error("startTranslationRecording: No audio input devices available")
            await MainActor.run {
                appState.errorMessage = String(localized: "No microphone found. Please connect a microphone.")
                appState.translationRecordingState = .error
                handleTranslationStateChange(.error)
                activeTranslationLanguagePair = nil
                activeTranslationTargetLanguage = nil
            }
            return
        }

        Log.app.info("startTranslationRecording: Setting state to processing")

        // Prevent App Nap during translation recording
        translationActivityToken = ProcessInfo.processInfo.beginActivity(
            options: [.userInitiated, .idleSystemSleepDisabled],
            reason: "Translation recording in progress"
        )

        // Show processing state while initializing audio (before we confirm it works)
        await MainActor.run {
            appState.translationRecordingState = .processing
            handleTranslationStateChange(.processing)
        }

        do {
            // Set up realtime callback BEFORE starting recorder (AudioRecorderService
            // snapshots onRealtimeAudioData at start time). WebSocket connects in background.
            setupRealtimeTranslationIfNeeded()
            installDictationEngineSwitch(job: .dictationTranslation, translateInto: targetLanguage)
            startDictationSilenceMonitor(job: .dictationTranslation, pushToTalk: translationPushToTalkService) { [weak self] in
                await self?.stopTranslationRecordingIfRecording()
            }

            Log.app.info("startTranslationRecording: Starting audio recording")
            _ = try await startAudioRecorderWithFallback(
                initialDevice: device,
                logPrefix: "startTranslationRecording"
            )
            Log.app.info("startTranslationRecording: Recording started successfully")

            // Only set recording state AFTER audio engine is confirmed working
            let recordingStateAfterStart = appState.translationRecordingState
            guard recordingStateAfterStart == .processing else {
                Log.app
                    .warning(
                        "startTranslationRecording: state changed during init (now \(recordingStateAfterStart)), aborting"
                    )
                audioRecorder.cancelRecording()
                _ = await stopTranslationRealtimeSession(finalize: false)
                if let token = translationActivityToken {
                    ProcessInfo.processInfo.endActivity(token)
                    translationActivityToken = nil
                }
                activeTranslationLanguagePair = nil
                activeTranslationTargetLanguage = nil
                return
            }
            await MainActor.run {
                appState.translationRecordingState = .recording
                appState.translationRecordingStartTime = Date()
                recordDiagnostic(.recordingStarted, job: .dictationTranslation)
                handleTranslationStateChange(.recording)
                configureRecordingFeedbackOutput(
                    native: .translation(targetLanguage: targetLanguage),
                    provider: routedTranslationProvider
                )
                connectDictationEngineSwitchToPanel(job: .dictationTranslation)
                showCloudLimitNotice(cloudLimit)

                // Pipe audio level to the selected recording feedback surface.
                let feedbackMode: RecordingMode = .translation(targetLanguage: translationPairLabel)
                audioLevelCancellable = audioRecorder.$audioLevel
                    .removeDuplicates()
                    .sink { [weak self] level in
                        self?.updateRecordingFeedbackAudioLevel(level, mode: feedbackMode)
                    }
            }

            wireDeviceLostNotification()

            // Activate escape cancel handler
            await MainActor.run {
                setupTranslationEscapeCancelHandler()
                setupTranslationForceSubmitHandler()
            }
        } catch is CancellationError {
            // Canceled while the engine was initializing; the canceller owns the state.
            Log.app.info("startTranslationRecording: canceled during audio initialization")
            _ = await stopTranslationRealtimeSession(finalize: false)
            if let token = translationActivityToken {
                ProcessInfo.processInfo.endActivity(token)
                translationActivityToken = nil
            }
            activeTranslationLanguagePair = nil
            activeTranslationTargetLanguage = nil
            return
        } catch let error as AudioTimeoutError {
            // Audio hardware timed out - likely coreaudiod is unresponsive or device is unavailable
            Log.app.error("startTranslationRecording: TIMEOUT - \(error.localizedDescription)")

            _ = await stopTranslationRealtimeSession(finalize: false)

            // End App Nap prevention
            if let token = translationActivityToken {
                ProcessInfo.processInfo.endActivity(token)
                translationActivityToken = nil
            }

            // Show specific error message for timeout
            await MainActor.run {
                reportFailure(error, job: .dictationTranslation)
                appState.errorMessage = error.localizedDescription
                appState.translationRecordingState = .error
                appState.translationRecordingStartTime = nil
                handleTranslationStateChange(.error)
                activeTranslationLanguagePair = nil
                activeTranslationTargetLanguage = nil
            }

            return
        } catch {
            // Handle any other errors during recording start
            Log.app.error("startTranslationRecording: ERROR - \(error.localizedDescription)")

            _ = await stopTranslationRealtimeSession(finalize: false)

            // End App Nap prevention
            if let token = translationActivityToken {
                ProcessInfo.processInfo.endActivity(token)
                translationActivityToken = nil
            }

            await MainActor.run {
                reportFailure(error, job: .dictationTranslation)
                appState.errorMessage = error.localizedDescription
                appState.translationRecordingState = .error
                appState.translationRecordingStartTime = nil
                handleTranslationStateChange(.error)
                activeTranslationLanguagePair = nil
                activeTranslationTargetLanguage = nil
            }
            return
        }

        // Save recovery state in case of crash
        if let path = audioRecorder.currentRecordingPath {
            let state = RecoveryState(
                tempFilePath: path,
                startTime: Date(),
                recordingType: .translation,
                translationTargetLanguage: targetLanguage,
                translationLanguageHints: SettingsStorage.shared.translationLanguageHints(for: pair)
            )
            RecoveryStateManager.shared.saveState(state)
        }
    }

    func stopTranslationRecording() async {
        Log.app.info("stopTranslationRecording: BEGIN")
        // Paste only into the app that was in front when the person pressed Stop.
        let pasteTargetPID = NSWorkspace.shared.frontmostApplication?.processIdentifier
        let sessionRequestId = realtimeRequestId(for: .dictationTranslation)
        recordDiagnostic(.recordingStopped, job: .dictationTranslation, requestId: sessionRequestId)
        defer {
            if let token = translationActivityToken {
                ProcessInfo.processInfo.endActivity(token)
                translationActivityToken = nil
            }
        }

        // Stop audio level piping
        audioLevelCancellable?.cancel()
        audioLevelCancellable = nil

        // Deactivate escape cancel handler
        EscapeCancelService.shared.deactivate()
        ForceSubmitService.shared.deactivate()

        // Capture recording start time for duration calculation
        let recordingStartTime = appState.translationRecordingStartTime
        let pair = activeTranslationLanguagePair ?? SettingsStorage.shared.resolveTranslationLanguagePair()
        let targetLanguage = activeTranslationTargetLanguage ?? pair.languageB

        // Capture stop time immediately for accurate duration
        let stopTime = Date()

        await MainActor.run {
            appState.translationRecordingState = .processing
            handleTranslationStateChange(.processing)
        }

        // Capture audio data first so it's available in both success and error paths
        var capturedAudioData: Data?
        let recordingId = UUID()
        let sourceDevice = audioRecorder.currentRecordingDeviceInfo
        let realtimeStopTask = Task { @MainActor in
            await self.stopDictationEngines(translating: true)
        }

        do {
            Log.app.info("stopTranslationRecording: Stopping audio recorder")
            let audioData = try await audioRecorder.stopRecording()
            Log.app.info("stopTranslationRecording: Got audio data, size = \(audioData.count) bytes")

            capturedAudioData = audioData

            var realtimeResult = await realtimeStopTask.value
            // After an engine switch every part is already in the target language, or kept when that failed.
            let switchedOwnEngine = dictationSwitchUsedOwnEngine
            let combined = await dictationSwitchResult(audioData: audioData, start: realtimeResult, translateInto: targetLanguage)
            if let combined { realtimeResult = combined }
            dictationEngineSwitch = nil
            let switchedText: String?
            var producedOutput: DictationOutput
            if let voiceCommand = await voiceTranslationCommand(in: realtimeResult.originalText) {
                let commandResult = await voiceCommandOutputText(voiceCommand)
                switchedText = commandResult.text
                producedOutput = commandResult.output
            } else {
                let output = await selectedRecordingFeedbackOutput()
                switchedText = try await switchedOutputText(
                    output,
                    native: .translation(targetLanguage: targetLanguage),
                    nativeText: realtimeResult.text,
                    originalText: realtimeResult.originalText,
                    audioData: audioData,
                    languageHints: SettingsStorage.shared.translationLanguageHints(for: pair),
                    allowAudioUpload: !switchedOwnEngine
                )
                producedOutput = switchedText == nil
                    ? .translation(targetLanguage: targetLanguage)
                    : output
            }
            let rawText: String
            var byokTranslationFailed = false
            if let switchedText {
                rawText = switchedText
            } else if translationByokPlan != nil, combined == nil {
                let transcript = realtimeResult.originalText.isEmpty
                    ? try await transcribeWithOwnEngine(job: .dictationTranslation, audioData: audioData)
                    : realtimeResult.originalText
                let step = await ByokTranslationStep.translate(
                    transcript,
                    targetLanguage: targetLanguage,
                    translator: DidunyTextTranslationService()
                )
                rawText = step.text
                byokTranslationFailed = !step.translated
                if byokTranslationFailed { producedOutput = .original }
                Log.app.info("stopTranslationRecording: ElevenLabs + Diduny translation (\(rawText.count) chars, translated=\(step.translated))")
            } else if !realtimeResult.text.isEmpty {
                rawText = realtimeResult.text
                Log.app.info("stopTranslationRecording: Using realtime translation (\(rawText.count) chars)")
            } else if routedTranslationProvider == .local {
                // Local Whisper — no WebSocket, transcribe from audio
                rawText = try await localWhisperTranslation(audioData: audioData, targetLanguage: targetLanguage)
                Log.app.info("stopTranslationRecording: Local Whisper translation (\(rawText.count) chars)")
            } else {
                rawText = try await transcriptionService.translateAndTranscribe(
                    audioData: audioData,
                    targetLanguage: targetLanguage,
                    languageHints: SettingsStorage.shared.translationLanguageHints(for: pair)
                )
                Log.app.info("stopTranslationRecording: HTTP cloud translation (\(rawText.count) chars)")
            }
            let cleanedRawText: String = if switchedText == nil, !realtimeResult.text.isEmpty {
                await cleanRealtimeResultText(
                    rawText,
                    realtimeResult: realtimeResult,
                    logPrefix: "Translation",
                    serverCleanup: translationByokPlan == nil && !switchedOwnEngine
                )
            } else {
                await TranscriptCleanupService.shared.clean(
                    rawText,
                    fillerWords: SettingsStorage.shared.fillerWords,
                    serverCleanup: translationByokPlan == nil && !switchedOwnEngine
                )
            }
            let outputText = producedOutput.targetLanguage == nil
                ? cleanedRawText
                : TranscriptCleanupService.replaceSemicolonsWithCommas(cleanedRawText)
            let text = ClipboardService.preparedMessageText(outputText)
            Log.app.info("stopTranslationRecording: Translation received (\(text.count) chars)")

            let processingState = appState.translationRecordingState
            guard processingState == .processing else {
                Log.app
                    .warning(
                        "stopTranslationRecording: state changed during processing (now \(processingState)), dropping result"
                    )
                return
            }

            // The clipboard history gets one "Translated" entry, not a copy made by the user.
            let history = ClipboardHistoryService.shared
            history.withoutCapture { clipboardService.copy(text: text, behavior: .raw, transient: true) }
            Log.app.info("stopTranslationRecording: Text copied to clipboard")
            var pasted = false

            if SettingsStorage.shared.autoPaste {
                Log.app.info("stopTranslationRecording: Auto-pasting")
                do {
                    try await clipboardService.paste(expectedProcessIdentifier: pasteTargetPID)
                    pasted = true
                    await submitAfterPasteIfRequested(hasText: !text.isEmpty)
                } catch ClipboardError.accessibilityNotGranted {
                    ForceSubmitService.shared.disarm()
                    Log.app.warning("stopTranslationRecording: Accessibility permission needed")
                    PermissionManager.shared.showPermissionAlert(for: .accessibility)
                } catch {
                    ForceSubmitService.shared.disarm()
                    Log.app.error("stopTranslationRecording: Paste failed - \(error.localizedDescription)")
                }
            } else {
                ForceSubmitService.shared.disarm()
            }
            history.recordDelivery(text, origin: .translated, pasted: pasted)

            await MainActor.run {
                appState.lastTranscription = text
                appState.isEmptyTranscription = false
                appState.translationRecordingState = .success
                appState.translationRecordingStartTime = nil
                handleTranslationStateChange(.success)
                activeTranslationLanguagePair = nil
                activeTranslationTargetLanguage = nil
            }
            Log.app.info("stopTranslationRecording: SUCCESS")
            recordDiagnostic(.transcriptionSucceeded, job: .dictationTranslation, requestId: sessionRequestId)
            if byokTranslationFailed {
                showRecordingFeedbackInfo(
                    message: String(localized: "Translation failed. Original text kept."),
                    mode: .translation(targetLanguage: translationPairLabel),
                    duration: 3
                )
            }
            let analyticsDuration = recordingStartTime.map { stopTime.timeIntervalSince($0) } ?? 0
            Task { await AnalyticsService.shared.record(
                duration: analyticsDuration,
                mode: routedTranslationProvider.rawValue,
                scenario: "translation",
                engine: analyticsEngine(for: .dictationTranslation)
            ) }

            let duration = recordingStartTime.map { stopTime.timeIntervalSince($0) } ?? 0
            let compressedData = await AudioCompressionService.compressToFLAC(audioData: audioData)
            capturedAudioData = compressedData
            RecordingsLibraryStorage.shared.saveRecording(
                id: recordingId,
                audioData: compressedData,
                type: producedOutput == .original ? .voice : .translation,
                duration: duration,
                transcriptionText: text,
                sourceDevice: sourceDevice,
                translationTargetLanguageCode: producedOutput.targetLanguage
            )

            if SettingsStorage.shared.playSoundOnCompletion {
                Log.app.info("stopTranslationRecording: Playing sound")
                CompletionSound.play()
            }

            RecoveryStateManager.shared.clearState()

        } catch is CancellationError {
            _ = await realtimeStopTask.value
            Log.app.info("stopTranslationRecording: Cancelled")
            await MainActor.run {
                appState.translationRecordingState = .idle
                appState.translationRecordingStartTime = nil
                handleTranslationStateChange(.idle)
                activeTranslationLanguagePair = nil
                activeTranslationTargetLanguage = nil
            }
            return
        } catch {
            _ = await realtimeStopTask.value
            Log.app.error("stopTranslationRecording: ERROR - \(error.localizedDescription)")
            let isEmptyTranscription: Bool = {
                guard case .emptyTranscription = error as? TranscriptionError else { return false }
                return true
            }()

            if isEmptyTranscription {
                RecoveryStateManager.shared.clearState()
                await MainActor.run {
                    appState.errorMessage = nil
                    appState.isEmptyTranscription = true
                    appState.translationRecordingState = .idle
                    appState.translationRecordingStartTime = nil
                    handleTranslationStateChange(.idle)
                    activeTranslationLanguagePair = nil
                    activeTranslationTargetLanguage = nil
                }
                showRecordingFeedbackInfo(
                    message: "No speech detected. Recording cancelled.",
                    mode: .translation(targetLanguage: translationPairLabel),
                    duration: 2.5
                )
                Log.app.info("stopTranslationRecording: Empty recording cancelled without saving")
                return
            }

            if let audioData = capturedAudioData {
                let duration = recordingStartTime.map { stopTime.timeIntervalSince($0) } ?? 0
                RecordingsLibraryStorage.shared.saveRecording(
                    id: recordingId,
                    audioData: audioData,
                    type: .translation,
                    duration: duration,
                    sourceDevice: sourceDevice,
                    translationTargetLanguageCode: targetLanguage
                )
                RecoveryStateManager.shared.clearState()
            }

            let processingState = appState.translationRecordingState
            guard processingState == .processing else {
                Log.app
                    .warning(
                        "stopTranslationRecording: state changed during processing (now \(processingState)), dropping error"
                    )
                return
            }
            await MainActor.run {
                reportFailure(error, job: .dictationTranslation, requestId: sessionRequestId)
                appState.errorMessage = error.localizedDescription
                appState.isEmptyTranscription = isEmptyTranscription
                appState.translationRecordingState = .error
                appState.translationRecordingStartTime = nil
                handleTranslationStateChange(.error)
                activeTranslationLanguagePair = nil
                activeTranslationTargetLanguage = nil
            }
        }

        Log.app.info("stopTranslationRecording: END")
    }

    // MARK: - Realtime Translation (WebSocket)

    private func setupRealtimeTranslationIfNeeded() {
        let feedbackMode: RecordingMode = .translation(targetLanguage: translationPairLabel)
        let onNoSpeech: () -> Void = { [weak self] in
            Task { @MainActor [weak self] in
                guard let self, appState.translationRecordingState == .recording else { return }
                await cancelTranslationRecording(forceDiscardAudio: true)
                showRecordingFeedbackInfo(
                    message: "No speech detected. Recording cancelled.",
                    mode: feedbackMode,
                    duration: 2.5
                )
            }
        }

        translationRealtimeService = nil
        if translationByokPlan != nil {
            if onDeviceSelection(for: .dictationTranslation) == STTProviderID.appleSpeech {
                // Apple: live text while speaking; the final text is translated on Stop.
                translationRealtimeService = AppleLiveTranscriptionService()
            } else if onDeviceSelection(for: .dictationTranslation) != nil {
                // Parakeet: the capture is transcribed on Stop, then translated.
                holdAndPreloadParakeetIfReady(for: .dictationTranslation)
                audioRecorder.onRealtimeAudioData = speechGatedAudioDelivery(deliver: { _ in }, onNoSpeech: onNoSpeech)
                translationRealtimeSessionEnabled = false
                translationRealtimeAccumulator = nil
                return
            } else if translationByokPlan?.mode == .live, let key = ProviderKeyStore.shared.key(for: STTProviderID.elevenLabs) {
                translationRealtimeService = ElevenLabsRealtimeService(apiKey: key)
            } else {
                // After-Stop model: no live stream; the batch request runs on Stop.
                audioRecorder.onRealtimeAudioData = speechGatedAudioDelivery(deliver: { _ in }, onNoSpeech: onNoSpeech)
                translationRealtimeSessionEnabled = false
                translationRealtimeAccumulator = nil
                return
            }
        } else if routedTranslationProvider != .cloud {
            audioRecorder.onRealtimeAudioData = speechGatedAudioDelivery(
                deliver: { _ in },
                onNoSpeech: onNoSpeech
            )
            translationRealtimeSessionEnabled = false
            translationRealtimeAccumulator = nil
            return
        }

        let pair = activeTranslationLanguagePair ?? SettingsStorage.shared.resolveTranslationLanguagePair()
        let target = translationTargetLanguage
        let accumulator = RealtimeTranslationAccumulator(targetLanguage: target)
        translationRealtimeAccumulator = accumulator

        let rtService = translationRealtimeService ?? realtimeTranscriptionService
        audioRecorder.onRealtimeAudioData = speechGatedAudioDelivery(
            deliver: { [weak rtService] pcmData in
                rtService?.sendAudioData(pcmData)
            },
            onNoSpeech: onNoSpeech
        )

        rtService.onTokensReceived = { [weak self, weak accumulator] tokens in
            if let accumulator {
                Task {
                    await accumulator.process(tokens: tokens)
                }
            }
            Task { @MainActor in
                self?.updateRecordingFeedbackTokens(tokens, mode: feedbackMode)
            }
        }

        let connectionStatusHandler: (RealtimeConnectionStatus) -> Void = { [weak self] status in
            Log.transcription.info("Translation RT status: \(String(describing: status))")
            Task { @MainActor in
                self?.updateRecordingFeedbackConnectionStatus(status, mode: feedbackMode)
            }
        }

        rtService.onSegmentBoundary = { [weak accumulator] _ in
            guard let accumulator else { return }
            Task {
                await accumulator.markSegmentBoundary()
            }
        }

        let errorHandler: (Error) -> Void = { [weak self] error in
            Log.transcription.error("Translation RT error: \(error.localizedDescription)")
            Task { @MainActor in
                self?.updateRecordingFeedbackConnectionStatus(.failed(error.localizedDescription), mode: feedbackMode)
            }
        }
        rtService.setConnectionHandlers(
            onError: errorHandler,
            onConnectionStatusChanged: connectionStatusHandler
        )

        translationRealtimeConnectionError = nil

        // Connect WebSocket in background — don't block recording start.
        // The token ties the result to this recording; Stop or the next start invalidates it (DICT-2).
        let connectToken = UUID()
        translationRealtimeConnectToken = connectToken
        translationRealtimeConnectionTask?.cancel()
        translationRealtimeConnectionTask = Task {
            do {
                let languageHints = SettingsStorage.shared.translationLanguageHints(for: pair)
                try await rtService.connect(
                    languageHints: languageHints,
                    strictLanguageHints: !languageHints.isEmpty,
                    audioConfig: .defaultPCM16kMono,
                    // ElevenLabs transcribes only; the Diduny text step translates after Stop.
                    translationConfig: self.translationRealtimeService == nil
                        ? RealtimeTranslationConfig(mode: .oneWay(targetLanguage: target))
                        : nil,
                    enableSpeakerDiarization: false
                )

                let current = await MainActor.run {
                    guard self.translationRealtimeConnectToken == connectToken else { return false }
                    self.translationRealtimeSessionEnabled = true
                    self.updateRecordingFeedbackConnectionStatus(.connected, mode: feedbackMode)
                    return true
                }
                guard current else {
                    if rtService !== self.realtimeTranscriptionService { await rtService.disconnect() }
                    return
                }
                Log.transcription.info("Translation RT connected (to \(target, privacy: .public))")
            } catch {
                await MainActor.run {
                    self.handleTranslationRealtimeConnectFailure(error, connectToken: connectToken, mode: feedbackMode)
                }
                Log.transcription.error("Translation RT connection failed: \(error.localizedDescription)")
            }
        }
    }

    /// A failed translation connect. A late failure of a stopped recording (stale token) must not clear the next
    /// recording's audio delivery (DICT-2).
    func handleTranslationRealtimeConnectFailure(_ error: Error, connectToken: UUID, mode feedbackMode: RecordingMode) {
        guard translationRealtimeConnectToken == connectToken else { return }
        audioRecorder.onRealtimeAudioData = nil
        translationRealtimeSessionEnabled = false
        translationRealtimeAccumulator = nil
        translationRealtimeConnectionError = error.localizedDescription
        updateRecordingFeedbackConnectionStatus(.failed(error.localizedDescription), mode: feedbackMode)
    }

    func stopTranslationRealtimeSession(finalize: Bool) async -> RealtimeSessionStopResult {
        let startedConnect = translationRealtimeConnectToken != nil || translationRealtimeConnectionTask != nil
        translationRealtimeConnectToken = nil
        translationRealtimeConnectionTask?.cancel()
        translationRealtimeConnectionTask = nil
        if !finalize {
            audioRecorder.onRealtimeAudioData = nil
        }

        let accumulator = translationRealtimeAccumulator
        let wasEnabled = translationRealtimeSessionEnabled
        let rtService = translationRealtimeService ?? realtimeTranscriptionService

        defer {
            audioRecorder.onRealtimeAudioData = nil
            translationRealtimeSessionEnabled = false
            translationRealtimeAccumulator = nil
            rtService.clearCallbacks()
        }

        guard wasEnabled else {
            // Stop beat the handshake (DICT-2): close the session so a late proxy_ready leaves no live socket.
            if startedConnect { await rtService.disconnect() }
            return .empty
        }

        let preFinalizeText: String = if finalize {
            await accumulator?.bestText(includeProvisional: true) ?? ""
        } else {
            ""
        }
        let optimisticCleanupTask = finalize
            ? startOptimisticRealtimeCleanup(for: preFinalizeText, serverCleanup: translationByokPlan == nil)
            : nil
        var finalizeResult: RealtimeFinalizeResult = .skipped
        if finalize {
            // Push the mic buffer that was filling at Stop so the last words reach the socket.
            await audioRecorder.flushRealtimeAudio()
            finalizeResult = await rtService.finalize(profile: .dictationFast)
        }
        await rtService.disconnect()

        let text = await (accumulator?.bestText(includeProvisional: true) ?? "")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        let preFinalizeTrimmed = preFinalizeText.trimmingCharacters(in: .whitespacesAndNewlines)
        let textChangedAfterFinalize = text != preFinalizeTrimmed
        let optimisticCleanedText: String?

        if let optimisticCleanupTask, !textChangedAfterFinalize {
            optimisticCleanedText = await optimisticCleanupTask.value
        } else {
            optimisticCleanupTask?.cancel()
            optimisticCleanedText = nil
        }

        Log.transcription.info(
            "Translation RT stop: finalizeProfile=\(finalizeResult.profileName), finished=\(finalizeResult.didReceiveFinishedSignal), timedOut=\(finalizeResult.timedOut), durationMs=\(finalizeResult.durationMs), tokensAfterFinalize=\(finalizeResult.tokensAfterFinalize), charsAfterFinalize=\(finalizeResult.charactersAfterFinalize), textChangedAfterFinalize=\(textChangedAfterFinalize), charsDelta=\(text.count - preFinalizeTrimmed.count), optimisticCleanupReused=\(optimisticCleanedText != nil)"
        )

        var result = RealtimeSessionStopResult(
            text: text,
            preFinalizeText: preFinalizeTrimmed,
            optimisticCleanedText: optimisticCleanedText,
            finalizeResult: finalizeResult
        )
        result.originalText = await accumulator?.originalText() ?? ""
        return result
    }

    // MARK: - Escape Cancel Handler

    private func setupTranslationEscapeCancelHandler() {
        let escapeService = EscapeCancelService.shared
        guard SettingsStorage.shared.escapeCancelEnabled else {
            escapeService.deactivate()
            return
        }

        escapeService.onProgressEscape = { [weak self] pressCount, _ in
            guard let self else { return }
            showRecordingInfoDuringActiveRecording(
                message: SettingsStorage.shared.escapeCancelRepeatHint(afterPressCount: pressCount),
                mode: .translation(targetLanguage: translationPairLabel),
                duration: 1.5
            )
        }

        // On second shortcut press (confirmed cancel): cancel recording
        escapeService.onCancel = { [weak self] keepAudio in
            Task { @MainActor in
                guard let self else { return }
                let shouldSaveAudio = keepAudio
                await self.cancelTranslationRecording()
                let message = shouldSaveAudio ? "Recording cancelled and saved" : "Recording cancelled"
                self.showRecordingFeedbackInfo(
                    message: message,
                    mode: .translation(targetLanguage: self.translationPairLabel)
                )
            }
        }

        escapeService.activate()
    }

    private func setupTranslationForceSubmitHandler() {
        ForceSubmitService.shared.activate { [weak self] in
            Task { @MainActor in await self?.stopTranslationRecordingIfRecording() }
        }
    }
}
