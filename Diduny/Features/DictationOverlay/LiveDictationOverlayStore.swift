import Foundation
import KeyboardShortcuts
import Observation

enum LiveDictationOverlayPhase: Equatable {
    case starting
    case recording
    case finalizing
    case processing
    case pasted
    case error(String)
    case info(String)
}

@Observable
@MainActor
final class LiveDictationOverlayStore {
    /// Read by the Stop and cancel hints only; tests inject their own (test-plan T1-SH).
    @ObservationIgnored var settings: SettingsStorage = .shared
    @ObservationIgnored var hotkeys: HotkeyRegistrar = KeyboardShortcutsRegistrar.shared
    var mode: RecordingMode = .voice
    /// False while the edge panel morphs out of its tab: a static skeleton shows
    /// instead of live content, so state updates never fight the entrance.
    var contentRevealed = true
    var phase: LiveDictationOverlayPhase = .starting
    var connectionStatus: RealtimeConnectionStatus = .disconnected
    var audioLevel: Float = 0
    /// Seconds left before "Stop after silence" ends the recording; nil when not counting down.
    var silenceCountdown: Int?
    var startedAt = Date()
    /// Set when a meeting is stopped; the timer shows the recorded length instead of counting.
    var endedAt: Date?
    /// Box text while the "Transcribing in background" hand-off is shown; nil otherwise.
    var backgroundHandoffDetail: String?
    /// Shown under the content while recording when the chosen mic failed and another one records.
    var micNotice: String?
    /// The Diduny Cloud limit is used up: what runs instead, or the one action that helps.
    var cloudLimitNotice: QuotaFallback.Notice?
    /// After a meeting's Stop on the floating panel: the header-only logo view; nil otherwise.
    var headerLanding: PasteMarkPlan.HeaderLanding?
    var finalText = ""
    var provisionalText = ""
    var copiedAt: Date?
    /// Copy new (Roman, 2026-11-17): the settled text at the last copy and the unfinished line copied with it.
    private(set) var copyMark: (settled: String, tail: String)?

    /// What `hasNewSinceCopy` depends on in a meeting (MEET-1).
    struct HasNewKey: Equatable {
        let revision: Int
        let copiedAt: Date?
        let phase: LiveDictationOverlayPhase
        let mode: RecordingMode
    }

    @ObservationIgnored private var hasNewMemo: (key: HasNewKey, value: Bool)?

    /// What the meeting rows depend on (MEET-1).
    struct MeetingRowsKey: Equatable {
        let revision: Int
        let markers: [MeetingSwitchMarker]
        let speakerLabels: Bool
    }

    @ObservationIgnored var meetingRowsMemo: (key: MeetingRowsKey, rows: [MeetingTranscriptLines.Row])?
    /// Meeting panel segment and engine per segment (WP-31). Seeded from Settings > Modes once WP-13 lands.
    var meetingSegment: MeetingSegment = .cloud
    var meetingEngines: [MeetingSegment: EngineID] = MeetingPanelState.defaultEngines
    /// The running meeting's switch state and where clicks go (ADR-0013). Nil handler: no meeting behind the panel.
    var meetingSwitch = MeetingSwitchDisplay()
    var meetingSwitchHandler: MeetingSwitchHandler?
    /// What the live STT stream produces for this session.
    private(set) var nativeOutput: DictationOutput = .original
    /// Output of the session or picked in the panel, before any spoken command.
    private(set) var pickedOutput: DictationOutput = .original
    /// "Translate into X" said as the first or last final words.
    private(set) var voiceCommand: VoiceTranslationCommand?
    /// Off after Undo or a manual pick, and when voice commands are off or unavailable.
    private(set) var listensForVoiceCommands = false
    /// Output for the whole recording at Stop.
    var selectedOutput: DictationOutput {
        voiceCommand?.output ?? pickedOutput
    }
    /// Empty hides the output picker.
    private(set) var outputOptions: [DictationOutput] = []
    /// Latest text-translated preview of the spoken words.
    var convertedPreview: (output: DictationOutput, source: String, text: String)?

    private var fallbackFinalText = ""
    private var fallbackProvisionalText = ""
    /// Finalized original-language words waiting for Soniox to emit their translated tokens.
    private var pendingOriginalFinalText = ""
    /// Meeting turns behind `MeetingLiveContent` (WP-31).
    let meetingTranscript = LiveTranscriptStore()
    /// Translate meeting: the session's pair, engine and two-way transcript (WP-32).
    var meetingTranslationPair = TranslationLanguagePair(languageA: "en", languageB: "uk")
    var meetingTranslationEngine: EngineID = .didunyCloud
    var meetingTranslation = TranslateMeetingTranscript(pair: TranslationLanguagePair(languageA: "en", languageB: "uk"))
    var meetingTranslationShowsOriginal = false
    /// A meeting's Translate field: what the live session translates into now; nil is Off.
    var meetingLiveTranslation: TranslationLanguagePair?
    /// Battery warning on This Mac (WP-16, WP-31).
    @ObservationIgnored private(set) lazy var powerSource = PowerSourceMonitor()

    var title: String {
        panelState.title
    }

    /// Engine of the running session (N6, N18); nil until the controller sets it at start.
    var sessionEngine: LiveSessionEngine?
    /// Settings > Languages, first in the Output menu.
    var yourLanguages: [String] = YourLanguages.defaultCodes

    /// What the live panel shows now.
    var panelState: LivePanelState {
        LivePanelState(
            mode: mode,
            phase: phase,
            connectionStatus: connectionStatus,
            engine: sessionEngine,
            output: mode.isMeeting ? .original : displayedOutput,
            hasText: hasText,
            previewPastLimit: selectedOutput != nativeOutput && !isPreviewable
        )
    }

    /// The Output the title and caption follow: the picked output, or the session's own target.
    private var displayedOutput: DictationOutput {
        if !outputOptions.isEmpty { return selectedOutput }
        if case let .translation(target) = mode { return .translation(targetLanguage: target) }
        return .original
    }

    /// Output menu: Original, your languages, all languages (01 §4 item 3).
    var outputMenu: PickerMenuModel {
        DictationOutputMenu.model(yourLanguages: yourLanguages, selected: selectedOutput)
    }

    var visibleText: String {
        // The pasted result replaces the live text once processing completes.
        guard selectedOutput != nativeOutput, phase != .pasted else { return bestText(includeProvisional: true) }
        if selectedOutput == .original {
            return spokenText
        }
        guard isShowingConvertedPreview, let convertedPreview else { return spokenText }
        return convertedPreview.text
    }

    /// Spoken words still waiting for a text-translated preview, or nil when
    /// the stream already produces the selected output.
    var outputSourceText: String? {
        guard selectedOutput != nativeOutput, selectedOutput != .original else { return nil }
        let text = voiceCommand?.remainingText ?? spokenText
        return text.isEmpty ? nil : text
    }

    /// The GET endpoint carries the text in the URL. Past this the preview cannot refresh, so the panel
    /// goes back to the spoken words instead of freezing on an old translation; Stop translates the final text.
    static let maxPreviewSourceBytes = 1500

    var isPreviewable: Bool {
        (outputSourceText?.utf8.count ?? 0) <= Self.maxPreviewSourceBytes
    }

    /// True while the panel shows the text-translated preview instead of the spoken words.
    var isShowingConvertedPreview: Bool {
        phase != .pasted && selectedOutput != nativeOutput && selectedOutput != .original
            && convertedPreview?.output == selectedOutput && isPreviewable
    }

    private var spokenFinalText: String {
        (nativeOutput == .original ? finalText : fallbackFinalText).trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private var spokenText: String {
        nativeOutput == .original
            ? bestText(includeProvisional: true)
            : composedText(final: fallbackFinalText, provisional: fallbackProvisionalText)
    }

    var displayText: String {
        guard mode == .meeting else { return visibleText }
        let structuredText = meetingTranscript.finalTranscriptText
        guard !structuredText.isEmpty else { return visibleText }

        let provisional = meetingTranscript.provisionalText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !provisional.isEmpty else { return structuredText }

        let speaker = meetingTranscript.provisionalSpeaker.map { "Speaker \($0): " } ?? ""
        return "\(structuredText)\n\n\(speaker)\(provisional)"
    }

    /// Spoken words not yet reflected in the displayed translation, shown in secondary colour so the
    /// panel keeps moving while a translation request or stream catches up.
    var untranslatedTail: String? {
        guard phase != .pasted else { return nil }
        if isShowingConvertedPreview, let preview = convertedPreview, let source = outputSourceText {
            guard source.hasPrefix(preview.source) else { return nil }
            let suffix = String(source.dropFirst(preview.source.count)).trimmingCharacters(in: .whitespacesAndNewlines)
            return suffix.isEmpty ? nil : suffix
        }
        if case .translation = mode, selectedOutput == nativeOutput,
           !finalText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
           provisionalText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            let tail = (pendingOriginalFinalText + fallbackProvisionalText).trimmingCharacters(in: .whitespacesAndNewlines)
            return tail.isEmpty ? nil : tail
        }
        return nil
    }

    var hasText: Bool {
        // Meeting text: `displayText` is not empty when the transcript has final text (MEET-1: no build).
        if mode == .meeting, meetingTranscript.hasFinalText { return true }
        return !displayText.isEmpty || untranslatedTail != nil
    }

    /// The start was refused because nobody is signed in: the message to show with the Sign in button.
    var signInRefusal: String? {
        guard case let .error(message) = phase, RunTimeRouting.offersSignIn(message) else { return nil }
        return message
    }

    var needsSignIn: Bool { signInRefusal != nil }

    var canStop: Bool {
        phase == .recording || phase == .starting
    }

    var stopShortcutHint: String? {
        guard canStop else { return nil }

        switch mode {
        case .voice:
            if let modifierHint = modifierToggleHint(
                key: settings.pushToTalkKey,
                isEnabled: settings.pushToTalkToggleEnabled,
                tapCount: settings.pushToTalkToggleTapCount
            ) {
                return modifierHint
            }
            return actionShortcutHint(.toggleRecording, pressCount: 1)
        case .translation:
            if let modifierHint = modifierToggleHint(
                key: settings.translationPushToTalkKey,
                isEnabled: settings.translationPushToTalkToggleEnabled,
                tapCount: settings.translationPushToTalkToggleTapCount
            ) {
                return modifierHint
            }
            return actionShortcutHint(
                .toggleTranslation,
                pressCount: 1
            )
        case .meeting:
            return actionShortcutHint(
                .toggleMeetingRecording,
                pressCount: 1
            )
        case .meetingTranslation:
            return actionShortcutHint(
                .toggleMeetingTranslation,
                pressCount: 1
            )
        case .fileTranscription:
            return nil
        }
    }

    var cancelShortcutHint: String? {
        guard canStop, settings.escapeCancelEnabled else { return nil }
        return repeatedShortcutHint(
            settings.escapeCancelShortcut.displayName,
            pressCount: settings.escapeCancelPressCount
        )
    }

    func reset(mode: RecordingMode) {
        self.mode = mode
        phase = .starting
        connectionStatus = .disconnected
        audioLevel = 0
        startedAt = Date()
        endedAt = nil
        backgroundHandoffDetail = nil
        micNotice = nil
        cloudLimitNotice = nil
        headerLanding = nil
        finalText = ""
        provisionalText = ""
        fallbackFinalText = ""
        fallbackProvisionalText = ""
        pendingOriginalFinalText = ""
        meetingTranscript.reset()
        applyMeetingDefaults()
        copiedAt = nil
        copyMark = nil
        nativeOutput = .original
        pickedOutput = .original
        voiceCommand = nil
        listensForVoiceCommands = false
        outputOptions = []
        convertedPreview = nil
        meetingSwitch = MeetingSwitchDisplay()
        meetingSwitchHandler = nil
        meetingLiveTranslation = nil
        sessionEngine = nil
    }

    func configureOutput(native: DictationOutput, options: [DictationOutput], listensForVoiceCommands: Bool) {
        nativeOutput = native
        pickedOutput = native
        voiceCommand = nil
        self.listensForVoiceCommands = listensForVoiceCommands
        outputOptions = options
        convertedPreview = nil
    }

    /// A manual pick, or Undo, wins over spoken commands for the rest of the recording.
    func pickOutput(_ output: DictationOutput) {
        pickedOutput = output
        voiceCommand = nil
        listensForVoiceCommands = false
    }

    /// Re-checks the start and end of the final words for a spoken command.
    func updateVoiceCommand() {
        guard listensForVoiceCommands else { return }
        applyVoiceCommand(VoiceTranslationCommand.detect(
            in: spokenFinalText,
            position: SettingsStorage.shared.voiceTranslationCommandPosition,
            languages: SettingsStorage.shared.voiceTranslationCommandLanguages
        ))
    }

    func applyVoiceCommand(_ command: VoiceTranslationCommand?) {
        guard listensForVoiceCommands, command != voiceCommand else { return }
        voiceCommand = command
    }

    func processTokens(_ tokens: [RealtimeToken]) {
        if mode == .meeting {
            meetingTranscript.processTokens(tokens)
        } else if mode == .meetingTranslation {
            meetingTranslation.process(tokens)
        }

        let isTranslationMode = switch mode {
        case .translation, .meetingTranslation:
            true
        case .voice, .meeting, .fileTranscription:
            false
        }

        // The mode can carry a display label ("→ UK"); tokens carry a code ("uk").
        let targetLanguage: String? = switch mode {
        case let .translation(target):
            (nativeOutput.targetLanguage ?? String(target.unicodeScalars.filter(CharacterSet.letters.contains))).lowercased()
        default: nil
        }
        let isSingleDirectionTranslation: Bool = if case .translation = mode { true } else { false }

        var provisionalPrimary = ""
        var provisionalFallback = ""

        for token in tokens where !token.text.isEmpty {
            let status = token.translationStatus?.lowercased()
            // Soniox does not translate speech already in the target language (`status == "none"`).
            // Keep those tokens in the primary output alongside translations (matching
            // RealtimeTranslationAccumulator) so mixing languages never drops earlier text.
            let isPrimaryOutput: Bool = if isTranslationMode {
                token.isTranslationOutput
                    || (targetLanguage != nil
                        && status == "none"
                        && (token.language == nil || token.language?.lowercased() == targetLanguage))
            } else {
                true
            }

            if token.isFinal {
                if isTranslationMode {
                    if isPrimaryOutput {
                        finalText += token.text
                        // Only a translation covers the waiting original words; target-language speech does not.
                        if token.isTranslationOutput { pendingOriginalFinalText = "" }
                    } else if isSingleDirectionTranslation {
                        pendingOriginalFinalText += token.text
                    }
                    if !token.isTranslationOutput {
                        fallbackFinalText += token.text
                    }
                } else {
                    finalText += token.text
                }
                continue
            }

            if isTranslationMode {
                if isPrimaryOutput {
                    provisionalPrimary += token.text
                }
                if !token.isTranslationOutput {
                    provisionalFallback += token.text
                }
            } else {
                provisionalPrimary += token.text
            }
        }

        if !provisionalPrimary.isEmpty || !provisionalFallback.isEmpty {
            provisionalText = provisionalPrimary
            fallbackProvisionalText = provisionalFallback
        } else if tokens.contains(where: \.isFinal) {
            provisionalText = ""
            fallbackProvisionalText = ""
        }
    }

    func markSegmentBoundary() {
        guard mode == .meeting else { return }
        meetingTranscript.markSegmentBoundary()
    }

    /// At a cut: the old engine's provisional text stays (ADR-0013 D1, C6).
    func commitProvisional() {
        meetingTranscript.commitProvisional()
        finalText += provisionalText
        provisionalText = ""
    }

    func bestText(includeProvisional: Bool) -> String {
        let primary = composedText(final: finalText, provisional: includeProvisional ? provisionalText : "")
        if !primary.isEmpty {
            return primary
        }

        return composedText(
            final: fallbackFinalText,
            provisional: includeProvisional ? fallbackProvisionalText : ""
        )
    }

    func markCopied() {
        copiedAt = Date()
        let settled = settledDisplayText
        copyMark = (settled, Self.text(displayText, after: settled))
    }

    /// What Copy new copies: the text after the settled text of the last copy, the unfinished line included,
    /// so a line copied unfinished comes again finished. Everything when the text before it changed.
    var textSinceCopy: String {
        guard let copyMark else { return displayText }
        return Self.text(displayText, after: copyMark.settled)
    }

    /// False when Copy new would copy nothing, or only the same unfinished line again.
    var hasNewSinceCopy: Bool {
        // Meeting panel with final text (MEET-1): the text then comes only from the transcript, so the
        // answer holds until the transcript, the copy or the phase changes.
        guard mode == .meeting, meetingTranscript.hasFinalText else { return computeHasNewSinceCopy() }
        let key = HasNewKey(revision: meetingTranscript.revision, copiedAt: copiedAt, phase: phase, mode: mode)
        if let hasNewMemo, hasNewMemo.key == key { return hasNewMemo.value }
        let value = computeHasNewSinceCopy()
        hasNewMemo = (key, value)
        return value
    }

    private func computeHasNewSinceCopy() -> Bool {
        let text = textSinceCopy
        return !text.isEmpty && text != copyMark?.tail
    }

    /// `displayText` without its unfinished line.
    private var settledDisplayText: String {
        if mode == .meeting, !meetingTranscript.finalTranscriptText.isEmpty { return meetingTranscript.finalTranscriptText }
        return bestText(includeProvisional: false)
    }

    private static func text(_ text: String, after settled: String) -> String {
        guard text.hasPrefix(settled) else { return text }
        return String(text.dropFirst(settled.count)).trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private func composedText(final: String, provisional: String) -> String {
        (final + provisional).trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private func modifierToggleHint(key: PushToTalkKey, isEnabled: Bool, tapCount: Int) -> String? {
        guard isEnabled, key != .none else { return nil }
        return repeatedShortcutHint(key.symbol, pressCount: tapCount)
    }

    private func actionShortcutHint(_ name: KeyboardShortcuts.Name, pressCount: Int) -> String? {
        guard let shortcut = hotkeys.getShortcut(for: name) else { return nil }
        return repeatedShortcutHint(String(describing: shortcut), pressCount: pressCount)
    }

    private func repeatedShortcutHint(_ shortcut: String, pressCount: Int) -> String {
        pressCount > 1 ? "\(shortcut) ×\(pressCount)" : shortcut
    }
}
