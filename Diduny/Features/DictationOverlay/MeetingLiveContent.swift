import SwiftUI

// MARK: - State

/// What the meeting live panel shows (design-spec 7.1, changes/01 section 2). Pure: inputs in, strings out.
/// The segment row lays out any count, but the segments come from `MeetingSegment` and its exhaustive switches,
/// so a fourth segment also needs a new case there.
@MainActor
struct MeetingPanelState {
    struct Segment: Equatable {
        let id: MeetingSegment
        let title: String
        let isEnabled: Bool
        let accessibilityID: String
    }

    struct Status: Equatable {
        let text: String
        /// Accent dot before the text (`livePanel.status` value `live`).
        let isLive: Bool
    }

    /// Defaults per segment until WP-13 supplies the Settings > Modes values (Proto:499).
    static let defaultEngines: [MeetingSegment: EngineID] = [
        .thisMac: .whisper, .cloud: .didunyCloud, .recordOnly: .whisper,
    ]

    static var batteryWarningText: String { String(localized: "On battery, live text on this Mac drains it fast.") }
    static var useCloudTitle: String { String(localized: "Use Cloud") }
    static var calmTitle: String { String(localized: "Recording without live text") }
    static var calmDetail: String { String(localized: "Pick Local or Cloud to see text from now on.") }
    static var connectingStatus: String { String(localized: "Recording · connecting...") }
    static var parakeetMissingText: String {
        String(localized: "Parakeet V3 is not downloaded. Until it is, Whisper Large v3 Turbo makes the transcript.")
    }

    let segment: MeetingSegment
    let segments: [Segment]
    /// The engine the segment runs (Parakeet on an Intel Mac shows Whisper).
    let engine: EngineID
    let engineName: String
    let fieldLabel: String
    let isFieldStatic: Bool
    let menu: PickerMenuModel
    let caption: String
    let status: Status
    let showsBatteryWarning: Bool
    /// Set when Record only uses Parakeet V3 and it is not downloaded.
    let parakeetDownloadBytes: Int64?

    /// Text stays on Record only, with a note under it; the box is calm only with nothing to show (D7).
    func showsCalmBox(hasText: Bool) -> Bool { segment == .recordOnly && !hasText }

    var downloadParakeetTitle: String? {
        parakeetDownloadBytes.map { bytes in
            let size = bytes.formatted(.byteCount(style: .file).locale(EngineLanguages.appLocale))
            return String(localized: "Download \(size)")
        }
    }

    init(
        segment: MeetingSegment,
        engines: [MeetingSegment: EngineID],
        isConnecting: Bool = false,
        runningIsLive: Bool = true,
        readiness: any EngineReadinessSource,
        isAppleSilicon: Bool = ParakeetModelStore.isSupportedHardware,
        isOnBattery: Bool,
        connection: RealtimeConnectionStatus,
        segmentsEnabled: Bool = true,
        capabilities: (EngineID) -> EngineCapabilities? = MeetingPanelState.registryCapabilities
    ) {
        func ready(_ id: EngineID) -> EngineReadiness { readiness.readiness(of: id) }
        /// Hidden: a key engine without a key, Parakeet on Intel (decision 6).
        func offered(_ id: EngineID) -> Bool {
            switch ready(id) {
            case .needsKey: false
            case .unsupportedHardware: id != .parakeet
            default: !(id == .parakeet && !isAppleSilicon)
            }
        }
        func usable(_ id: EngineID) -> Bool {
            switch ready(id) {
            case .ready: true
            case .notDownloaded: id == .parakeet
            default: false
            }
        }
        func groups(_ seg: MeetingSegment) -> [(id: String, header: String?, engines: [EngineID])] {
            switch seg {
            case .thisMac: [("engines", nil, [.whisper, .appleSpeech].filter(offered))]
            case .cloud: [("engines", nil, [.didunyCloud, .elevenLabs].filter(offered))]
            case .recordOnly: [
                ("onThisMac", String(localized: "On this Mac, recommended"), [.whisper, .parakeet, .appleSpeech].filter(offered)),
                ("cloud", String(localized: "Cloud"), [.didunyCloud, .elevenLabs].filter(offered)),
            ]
            }
        }

        self.segment = segment
        segments = MeetingSegment.allCases.map { seg in
            Segment(
                id: seg,
                title: EngineCaptions.startsIn(seg).title,
                // Clickable even with no usable engine: the click says why (N20). Not before the recording runs:
                // until then nothing would route the click.
                isEnabled: segmentsEnabled,
                accessibilityID: "livePanel.segment." + Self.testID(seg)
            )
        }

        let list = groups(segment)
        let all = list.flatMap(\.engines)
        let picked = engines[segment] ?? Self.defaultEngines[segment] ?? .didunyCloud
        let resolved = all.contains(picked) ? picked : (segment == .recordOnly && picked == .parakeet ? .whisper : all.first ?? picked)
        engine = resolved
        engineName = Self.name(resolved)
        fieldLabel = segment == .recordOnly ? String(localized: "Transcript after Stop") : String(localized: "Engine")
        isFieldStatic = all.count <= 1

        menu = PickerMenuModel(
            groups: list.map { group in
                PickerMenuGroup(id: group.id, header: group.header, rows: group.engines.map { id in
                    let state = ready(id)
                    let subline: String? = if usable(id) {
                        capabilities(id).map {
                            EngineCaptions.meetingPanelMenuSubline(segment: segment, caps: $0, readiness: state)
                        }
                    } else {
                        Self.reason(state)
                    }
                    return PickerMenuRow(id: id.rawValue, title: Self.name(id), subline: subline, isEnabled: usable(id))
                })
            },
            selectedID: resolved.rawValue
        )
        caption = capabilities(resolved).map { EngineCaptions.meetingPanelCaption(segment: segment, caps: $0) } ?? ""

        if isConnecting {
            status = Status(text: Self.connectingStatus, isLive: runningIsLive)
        } else if segment == .recordOnly {
            status = Status(text: String(localized: "Recording, no live text"), isLive: false)
        } else {
            switch connection {
            case .connected: status = Status(text: String(localized: "Recording live"), isLive: true)
            case .connecting: status = Status(text: String(localized: "Connecting"), isLive: false)
            case .reconnecting: status = Status(text: String(localized: "Reconnecting"), isLive: false)
            case .failed: status = Status(text: String(localized: "Recording offline"), isLive: false)
            case .disconnected: status = Status(text: String(localized: "Recording"), isLive: false)
            }
        }
        showsBatteryWarning = segment == .thisMac && isOnBattery
        if segment == .recordOnly, resolved == .parakeet, case let .notDownloaded(bytes) = ready(.parakeet) {
            parakeetDownloadBytes = bytes
        } else {
            parakeetDownloadBytes = nil
        }
    }

    static func registryCapabilities(_ id: EngineID) -> EngineCapabilities? {
        ProviderRegistry.shared.module(id: id.rawValue).flatMap {
            EngineCapabilities.make($0, activeWhisperModel: nil)
        }
    }

    /// Test-plan 2.1 segment ids.
    static func testID(_ segment: MeetingSegment) -> String {
        switch segment {
        case .thisMac: "localLive"
        case .cloud: "cloudLive"
        case .recordOnly: "recordOnly"
        }
    }

    /// Panel names (Proto `ENG`); proper nouns, not localized.
    nonisolated static func name(_ id: EngineID) -> String {
        switch id {
        case .didunyCloud: "Diduny Cloud"
        case .elevenLabs: "ElevenLabs"
        case .whisper: "Whisper"
        case .parakeet: "Parakeet V3"
        case .appleSpeech: "Apple Speech"
        }
    }

    /// Disabled row subline (01 section 2 states).
    private static func reason(_ readiness: EngineReadiness) -> String {
        switch readiness {
        case .noQuota: String(localized: "Diduny quota used up")
        case .notDownloaded: String(localized: "Download a local Whisper model in Settings.")
        case .signedOut: String(localized: "Sign in to record.")
        case .ready, .needsKey, .unsupportedHardware, .unavailable: String(localized: "Not available on this Mac")
        }
    }
}

// MARK: - Translate field

/// The Translate field next to Engine in a meeting on Diduny Cloud: Off or a pair, switchable while it records.
struct MeetingTranslateField: Equatable {
    enum Pick: Equatable {
        case translation(TranslationLanguagePair?)
        case otherLanguages
    }

    static let offRowID = "translateOff"

    let pair: TranslationLanguagePair?
    /// Pairs made from Your languages, as Between offers them.
    let offeredPairs: [TranslationLanguagePair]
    var locale: Locale = EngineLanguages.appLocale

    var value: String { pair?.shortLabel ?? String(localized: "Off") }

    /// Replaces the engine caption while a pair is on.
    var caption: String? { pair == nil ? nil : String(localized: "Live · both directions · speaker labels") }

    /// Between's pairs, then Off while a pair is on, then "Other languages...".
    var menu: PickerMenuModel {
        typealias RowID = TranslateMeetingPanelModel.RowID
        var other: [PickerMenuRow] = []
        if pair != nil {
            other.append(PickerMenuRow(id: Self.offRowID, title: String(localized: "Off"), subline: String(localized: "Transcribe only, from now on")))
        }
        other.append(PickerMenuRow(
            id: RowID.otherLanguages,
            title: String(localized: "Other languages..."),
            subline: String(localized: "Add them to Your languages in Settings")
        ))
        return PickerMenuModel(
            groups: [
                PickerMenuGroup(
                    id: "pairs",
                    header: String(localized: "Both directions, between your languages"),
                    rows: offeredPairs.map { PickerMenuRow(id: RowID.pair($0), title: $0.fullName(locale: locale)) }
                ),
                PickerMenuGroup(id: "other", rows: other),
            ],
            selectedID: pair.flatMap { pair in offeredPairs.first { $0.hasSameLanguages(as: pair) } }.map(RowID.pair),
            search: .never
        )
    }

    func pick(rowID id: String) -> Pick? {
        if id == Self.offRowID { return .translation(nil) }
        if id == TranslateMeetingPanelModel.RowID.otherLanguages { return .otherLanguages }
        return offeredPairs.first { TranslateMeetingPanelModel.RowID.pair($0) == id }.map { .translation($0) }
    }
}

// MARK: - Transcript lines

/// Live meeting transcript as label lines and paragraphs, no timestamps (01 section 2 item 6).
/// Marker lines ("06:22 · switched to Cloud") sit where the switch happened; they never reach Copy or the library.
enum MeetingTranscriptLines {
    enum Line: Equatable {
        case speaker(String)
        case text(String)
        case marker(String)
        /// Under a marker: what happens to the time without live text.
        case note(String)
    }

    struct Turn: Equatable {
        let speaker: String?
        let text: String
        /// Stable identity of the turn (the segment id; "provisional" for the unfinished one). Nil: its index.
        var id: String? = nil
    }

    /// A line with an id that stays the same while later turns arrive (MEET-1), so the view keeps its rows.
    struct Row: Identifiable, Equatable {
        let id: String
        let line: Line
    }

    static func make(turns: [Turn], speakerLabels: Bool, markers: [MeetingSwitchMarker] = [], translateMeeting: Bool = false) -> [Line] {
        rows(turns: turns, speakerLabels: speakerLabels, markers: markers, translateMeeting: translateMeeting).map(\.line)
    }

    static func rows(turns: [Turn], speakerLabels: Bool, markers: [MeetingSwitchMarker] = [], translateMeeting: Bool = false) -> [Row] {
        var rows: [Row] = []
        var lastSpeaker: String?
        func addMarkers(where isDue: (MeetingSwitchMarker) -> Bool) {
            for (index, marker) in markers.enumerated() where isDue(marker) {
                rows.append(Row(id: "marker-\(index)", line: .marker(MeetingSwitchText.marker(marker, translateMeeting: translateMeeting))))
                if let note = MeetingSwitchText.gapNote(marker) { rows.append(Row(id: "note-\(index)", line: .note(note))) }
            }
        }
        for (index, turn) in turns.enumerated() {
            addMarkers { $0.afterTurnCount == index }
            let text = turn.text.trimmingCharacters(in: .whitespaces)
            guard !text.isEmpty else { continue }
            let id = turn.id ?? String(index)
            if speakerLabels, let speaker = turn.speaker, speaker != lastSpeaker {
                rows.append(Row(id: "speaker-\(id)", line: .speaker(label(speaker))))
                lastSpeaker = speaker
            }
            rows.append(Row(id: "text-\(id)", line: .text(text)))
        }
        addMarkers { $0.afterTurnCount >= turns.count }
        return rows
    }

    static func label(_ speaker: String) -> String {
        Int(speaker).map { String(localized: "Speaker \($0)") } ?? speaker
    }
}

// MARK: - View

/// Meeting rows of the live panel (variant B): one route well with the segments and meter over
/// "via Engine · Translate", then the caption, warnings and body. The shell (WP-30) draws the
/// header (status from `state.status`) and the controls (Copy enabled from `state.isCopyEnabled`).
struct MeetingLiveContent<Waveform: View>: View {
    let state: MeetingPanelState
    let lines: [MeetingTranscriptLines.Row]
    @Binding var segment: MeetingSegment
    let onPickEngine: (EngineID) -> Void
    let onDownloadParakeet: () -> Void
    /// A failure or persistent line under the engine, with its link's action.
    var switchLine: MeetingSwitchText.Line?
    var onFailureAction: () -> Void = {}
    /// The Translate field next to Engine; nil hides it.
    var translate: MeetingTranslateField?
    var onPickTranslation: (TranslationLanguagePair?) -> Void = { _ in }
    var onOpenLanguages: () -> Void = {}
    /// The level meter at the end of the segment row (`LiveInlineMeter`).
    @ViewBuilder let waveform: () -> Waveform
    /// A switch can cut live text or open a socket, so arrows only move this; Space or Return commits.
    @FocusState private var focusedSegment: MeetingSegment?

    var body: some View {
        VStack(alignment: .leading, spacing: DS.Panel.blockGap) {
            routeWell
            notes
            if state.showsCalmBox(hasText: !lines.isEmpty) {
                CalmBox(
                    title: LocalizedStringKey(MeetingPanelState.calmTitle),
                    detail: LocalizedStringKey(MeetingPanelState.calmDetail),
                    height: DS.Size.transcriptMeeting
                )
            } else {
                TranscriptBox(height: DS.Size.transcriptMeeting) {
                    // Stable ids (MEET-1): rows already shown keep their views while new turns arrive.
                    ForEach(lines) { row in MeetingLineView(line: row.line).equatable() }
                        // Selected text gets the selection button (Translate, Copy, Add to vocabulary).
                        .textSelection(.enabled)
                }
            }
        }
    }

    /// Local / Cloud / Record only and the meter, then the engine and Translate pickers in one line.
    private var routeWell: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: DS.Space.sm) {
                ModeSegments(
                    items: state.segments.map {
                        .init(id: $0.id, title: LocalizedStringKey($0.title), isEnabled: $0.isEnabled, accessibilityID: $0.accessibilityID)
                    },
                    selection: $segment,
                    focus: $focusedSegment,
                    segmentHeight: 22
                )
                .fixedSize()
                Spacer(minLength: 0)
                waveform()
            }
            HStack(spacing: DS.Space.xs) {
                RouteBarJoiner(text: state.segment == .recordOnly ? LocalizedStringKey(state.fieldLabel) : "via")
                    .padding(.leading, 2)
                engineField.fixedSize(horizontal: true, vertical: false)
                if let translate {
                    RouteBarJoiner(text: "· Translate")
                    // The compact layout does not draw the label; VoiceOver reads it.
                    PickerField(
                        label: "Translate", value: translate.value, layout: .compactInline, menuAlignment: .trailing,
                        identifier: "livePanel.translate", menu: { translate.menu },
                        onPick: { id in
                            switch translate.pick(rowID: id) {
                            case let .translation(pair): onPickTranslation(pair)
                            case .otherLanguages: onOpenLanguages()
                            case nil: break
                            }
                        }
                    )
                    .fixedSize(horizontal: true, vertical: false)
                }
                Spacer(minLength: 0)
            }
        }
        .padding(6)
        .floatingGlassWell(cornerRadius: DS.Radius.box)
    }

    /// The caption and the lines a switch, the battery or a missing model add.
    private var notes: some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(verbatim: translate?.caption ?? state.caption)
                .font(DS.Font.meta)
                .foregroundStyle(DS.Palette.secondary)
                .lineSpacing(DS.Font.LineSpacing.meta)
                .accessibilityIdentifier("livePanel.caption")
            if state.showsBatteryWarning {
                WarningLine(
                    message: MeetingPanelState.batteryWarningText,
                    linkTitle: MeetingPanelState.useCloudTitle,
                    action: { segment = .cloud }, id: "livePanel.batteryWarning", linkID: "livePanel.useCloud"
                )
            }
            if let switchLine {
                WarningLine(
                    message: switchLine.message, linkTitle: switchLine.linkTitle,
                    action: onFailureAction, id: "livePanel.switchLine", linkID: "livePanel.switchLineAction"
                )
            }
            if let download = state.downloadParakeetTitle {
                WarningLine(
                    message: MeetingPanelState.parakeetMissingText, linkTitle: download,
                    action: onDownloadParakeet, id: "livePanel.parakeetMissing", linkID: "livePanel.downloadParakeet"
                )
            }
        }
    }

    @ViewBuilder private var engineField: some View {
        if state.isFieldStatic {
            PickerField(staticLabel: nil, value: state.engineName, layout: .compactInline, identifier: "livePanel.engine")
                .accessibilityLabel(Text(LocalizedStringKey(state.fieldLabel)))
                .accessibilityValue(Text(verbatim: state.engineName))
        } else {
            PickerField(
                label: LocalizedStringKey(state.fieldLabel), value: state.engineName, layout: .compactInline,
                identifier: "livePanel.engine", menu: { state.menu },
                onPick: { id in EngineID(rawValue: id).map(onPickEngine) }
            )
        }
    }

}

/// One line of the meeting transcript; equal lines skip their body (MEET-1).
struct MeetingLineView: View, Equatable {
    let line: MeetingTranscriptLines.Line

    var body: some View {
        switch line {
        case let .speaker(label):
            Text(verbatim: label)
                .font(DS.Font.captionStrong)
                .foregroundStyle(DS.Palette.accentText)
                .accessibilityIdentifier("livePanel.speakerLine")
        case let .text(text):
            Text(verbatim: text)
        case let .marker(text):
            Text(verbatim: text)
                .font(DS.Font.caption)
                .foregroundStyle(DS.Palette.secondary)
                .accessibilityIdentifier("livePanel.marker")
        case let .note(text):
            Text(verbatim: text)
                .font(DS.Font.caption)
                .foregroundStyle(DS.Palette.secondary)
                .accessibilityIdentifier("livePanel.gapNote")
        }
    }
}
