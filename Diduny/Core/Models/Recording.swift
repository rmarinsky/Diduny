import Foundation
import SwiftUI

struct RecordingDeviceInfo: Codable, Equatable {
    let uid: String
    let name: String
    let transportType: String
    let sampleRate: Double
    let channelCount: Int
    let wasDefaultRoute: Bool
}

/// Describes how a recording entered the library via a non-normal stop path.
/// `nil` on `Recording.recoverySource` means the recording was stopped normally.
enum RecoverySource: String, Codable {
    /// The recording was assembled from an orphaned in-progress session directory
    /// (e.g. after a crash, force-quit, or sleep interruption).
    case orphanedSession
    // Future cases: .importedFile, .crashRecovery — out of scope for M0.
}

struct TimedTranscriptSegment: Codable, Equatable {
    let startMilliseconds: Int
    let endMilliseconds: Int?
    let speaker: String?
    let text: String

    init(
        startMilliseconds: Int,
        endMilliseconds: Int? = nil,
        speaker: String? = nil,
        text: String
    ) {
        self.startMilliseconds = startMilliseconds
        self.endMilliseconds = endMilliseconds
        self.speaker = speaker
        self.text = text
    }

    var timestampLabel: String {
        let totalSeconds = max(0, startMilliseconds) / 1000
        let hours = totalSeconds / 3600
        let minutes = (totalSeconds % 3600) / 60
        let seconds = totalSeconds % 60
        return hours > 0
            ? String(format: "%d:%02d:%02d", hours, minutes, seconds)
            : String(format: "%02d:%02d", minutes, seconds)
    }

    /// Human readable speaker name, e.g. `Speaker 1`. `nil` when the provider
    /// returned no diarization for this segment.
    var speakerLabel: String? {
        guard let speaker else { return nil }
        let trimmed = speaker.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }
        if trimmed.range(of: "speaker", options: [.caseInsensitive, .anchored]) != nil {
            return trimmed
        }
        return "Speaker \(trimmed)"
    }

    /// One transcript line carrying the timestamp and, when available, the speaker.
    var formattedLine: String {
        if let speakerLabel {
            return "[\(timestampLabel)] \(speakerLabel): \(text)"
        }
        return "[\(timestampLabel)] \(text)"
    }
}

enum TimedTranscriptRenderer {
    /// Renders timed segments as `[mm:ss] Speaker N: text` blocks, falling back to
    /// the plain transcript when no timed segments exist.
    static func render(segments: [TimedTranscriptSegment]?, fallbackText: String) -> String {
        guard let segments, !segments.isEmpty else { return fallbackText }
        let rendered = segments
            .map(\.formattedLine)
            .joined(separator: "\n\n")
        return rendered.isEmpty ? fallbackText : rendered
    }
}

struct TranscriptVersion: Identifiable, Codable, Equatable {
    enum Kind: String, Codable {
        case cloud
        case local
        case translation
    }

    let id: UUID
    let createdAt: Date
    let kind: Kind
    let provider: String?
    let modelIdentifier: String?
    let sourceLanguageCode: String?
    let targetLanguageCode: String?
    let text: String
    let segments: [TimedTranscriptSegment]?
    let provenance: GeneratedTranscriptProvenance?
    var sourceTrimRange: AudioTrimRange? = nil

    init(
        id: UUID = UUID(),
        createdAt: Date = Date(),
        kind: Kind,
        provider: String? = nil,
        modelIdentifier: String? = nil,
        sourceLanguageCode: String? = nil,
        targetLanguageCode: String? = nil,
        text: String,
        segments: [TimedTranscriptSegment]? = nil,
        provenance: GeneratedTranscriptProvenance? = nil,
        sourceTrimRange: AudioTrimRange? = nil
    ) {
        self.id = id
        self.createdAt = createdAt
        self.kind = kind
        self.provider = provider
        self.modelIdentifier = modelIdentifier
        self.sourceLanguageCode = sourceLanguageCode
        self.targetLanguageCode = targetLanguageCode
        self.text = text
        self.segments = segments
        self.provenance = provenance
        self.sourceTrimRange = sourceTrimRange
    }

    /// Transcript exactly as shown in the UI: timestamps and speaker labels when the
    /// version carries timed segments, plain text otherwise. Use this for copy/export
    /// so the clipboard matches what the user sees on screen.
    var displayText: String {
        TimedTranscriptRenderer.render(segments: segments, fallbackText: text)
    }
}

struct Recording: Identifiable, Codable, Equatable {
    let id: UUID
    let createdAt: Date
    /// Wall-clock end of the capture session. `nil` while status is `.recording`
    /// (or on legacy rows that only stored `durationSeconds`).
    var endedAt: Date? = nil
    let type: RecordingType
    /// Changes when the stored file is re-encoded (`RecordingsLibraryStorage.compactStoredAudio`).
    var audioFileName: String
    let durationSeconds: TimeInterval
    var fileSizeBytes: Int64
    var status: ProcessingStatus
    var transcriptionText: String?
    var errorMessage: String?
    /// Ephemeral UI hint for live rows (e.g. "Reconnecting…"). Not a hard error.
    var statusDetail: String? = nil
    var processedAt: Date?
    var chapters: [MeetingChapter]?
    let sourceDevice: RecordingDeviceInfo?
    var translationTargetLanguageCode: String? = nil
    /// Marks a recording that originated from a recovery path rather than a normal
    /// stop; intended to drive the "Recovered" badge in the library and the
    /// detail-view notice. Once set it is preserved (never cleared), including
    /// across `RecordingsLibraryStorage.replaceStoredAudioFile`.
    var recoverySource: RecoverySource?
    /// Original Finder name for explicitly imported media. Optional so metadata
    /// written by older releases remains decodable.
    var sourceFileName: String?
    /// Byte size of the original imported media. Combined with `sourceFileName`
    /// to avoid treating unrelated same-named files as duplicates.
    var sourceFileSizeBytes: Int64?
    /// Canonical provider identity for recordings acquired from a remote source.
    /// Optional so recordings written before URL transcription remain decodable.
    var remoteSource: RemoteMediaSourceMetadata?
    /// Provider captions stay separate from Diduny's generated transcript.
    var sourceCaptionArtifacts: [TranscriptArtifact]?
    /// Identifies which Diduny provider produced `transcriptionText`.
    var generatedTranscriptProvenance: GeneratedTranscriptProvenance?
    /// Phrase-level timestamps from the generated transcript provider.
    /// Optional so recordings created by older releases remain decodable.
    var transcriptSegments: [TimedTranscriptSegment]?
    var title: String? = nil
    var description: String? = nil
    var transcriptHistory: [TranscriptVersion]? = nil
    /// Non-destructive selection; duration and audio file always describe the original.
    var trimRange: AudioTrimRange? = nil
    /// Optional local calendar context. Older recordings decode without it.
    var calendarMeeting: CalendarMeeting? = nil
    /// Events that fit equally well when linking automatically; the person picks one.
    var calendarCandidates: [CalendarMeeting]? = nil
    /// The person removed the link, so automatic linking leaves this recording alone.
    var calendarLinkDeclined: Bool? = nil
    /// Free-text project, e.g. "Diduny". Set in the recording or by an agent the user asked.
    var project: String? = nil
    /// Free-text topics.
    var tags: [String]? = nil
    /// People this recording is about or with, beyond the calendar attendees.
    var people: [String]? = nil
    /// Recognizer speaker label ("Speaker 1") to a person's name. Set only by the user in the app.
    var speakerNames: [String: String]? = nil

    /// Attendees, linked people and named speakers, without repeats, in that order.
    var allPeople: [String] {
        var seen = Set<String>()
        let names = (calendarMeeting?.attendees ?? []).compactMap { $0.name ?? $0.email }
            + (people ?? []) + (speakerNames.map { Array($0.values).sorted() } ?? [])
        return names.filter { !$0.isEmpty && seen.insert($0.lowercased()).inserted }
    }

    /// Whether the person's name is among the attendees, linked people or named speakers (case-insensitive part match).
    func involves(person: String) -> Bool {
        let query = person.lowercased()
        let emails = (calendarMeeting?.attendees ?? []).compactMap(\.email)
        return (allPeople + emails).contains { $0.lowercased().contains(query) }
    }

    var effectiveDurationSeconds: TimeInterval {
        guard let trimRange, trimRange.isValid(for: durationSeconds) else { return durationSeconds }
        return trimRange.durationSeconds
    }

    var canTrimAudio: Bool {
        hasAttachedAudio && durationSeconds.isFinite && durationSeconds > 0
            && !status.isInProgressCapture && status != .processing
    }

    var isYouTubeVideo: Bool {
        remoteSource?.provider == YouTubeRemoteMediaSource.provider
    }

    var libraryDisplayName: String {
        isYouTubeVideo ? "YouTube Video" : type.displayName
    }

    var libraryIconName: String {
        isYouTubeVideo ? "play.rectangle.fill" : type.iconName
    }

    var libraryBrandColor: Color {
        isYouTubeVideo ? .red : type.brandColor
    }

    /// What names this particular recording: the person's own title, else the linked calendar
    /// meeting's title, else the remote media title or imported file name. `nil` when nothing
    /// but the recording type is known.
    var specificTitle: String? {
        customTitle ?? calendarMeeting?.title.nilIfBlank ?? remoteSource?.title ?? sourceFileName
    }

    /// The title the person typed. Older releases prefilled the title field with the type's name, so
    /// "Save Details" stored "Meeting" or "Зустріч" as a title; that stored name is not one.
    /// Ceiling: a person who now types exactly their recording's type name sees the derived name instead.
    var customTitle: String? {
        guard let title = title?.nilIfBlank, !type.storedNamePlaceholders.contains(title) else { return nil }
        return title
    }

    var displayTitle: String {
        specificTitle ?? libraryDisplayName
    }

    /// True when a durable audio file name has been attached (playable once on disk).
    /// Why the last recovery attempt failed, for the list row and the detail.
    var recoveryFailureMessage: String? {
        status == .needsRecovery ? statusDetail : nil
    }

    var hasAttachedAudio: Bool {
        !audioFileName.isEmpty
    }

    /// End time for UI: explicit `endedAt`, else `createdAt + duration` for legacy rows.
    var resolvedEndedAt: Date? {
        if let endedAt { return endedAt }
        guard durationSeconds > 0 else { return nil }
        return createdAt.addingTimeInterval(durationSeconds)
    }

    var resolvedTranscriptHistory: [TranscriptVersion] {
        if let transcriptHistory, !transcriptHistory.isEmpty {
            return transcriptHistory
        }
        guard let transcriptionText, !transcriptionText.isEmpty else { return [] }
        let provider = generatedTranscriptProvenance?.provider
        let kind: TranscriptVersion.Kind = if status == .translated || translationTargetLanguageCode != nil {
            .translation
        } else if provider?.localizedCaseInsensitiveContains("local") == true
            || provider?.localizedCaseInsensitiveContains("whisper") == true
        {
            .local
        } else {
            .cloud
        }
        return [TranscriptVersion(
            id: id,
            createdAt: processedAt ?? createdAt,
            kind: kind,
            provider: provider,
            targetLanguageCode: translationTargetLanguageCode,
            text: transcriptionText,
            segments: transcriptSegments,
            provenance: generatedTranscriptProvenance
        )]
    }

    /// Same answer as `displayTranscriptText != nil`, without building the text (LIB-2).
    var hasDisplayTranscript: Bool { !(transcriptionText?.isEmpty ?? true) }

    var displayTranscriptText: String? {
        guard let transcriptionText, !transcriptionText.isEmpty else { return nil }
        return TimedTranscriptRenderer.render(
            segments: transcriptSegments,
            fallbackText: transcriptionText
        )
    }

    var requiresLocalTranscription: Bool {
        type == .fileTranscription
    }

    /// Nested to avoid conflict with RecoveryState.RecordingType
    enum RecordingType: String, Codable, CaseIterable {
        case voice
        case translation
        case meeting
        case meetingTranslation
        case fileTranscription

        /// This type's name as releases up to v2.17.0 saved it into titles, in English or Ukrainian.
        /// A fixed record of what shipped, so later translations never hide a title the person typed.
        var storedNamePlaceholders: Set<String> {
            switch self {
            case .voice: ["Voice", "Голос"]
            case .translation: ["Translation", "Переклад"]
            case .meeting: ["Meeting", "Зустріч"]
            case .meetingTranslation: ["Meeting Translation", "Переклад зустрічі"]
            case .fileTranscription: ["File Transcription", "Транскрипція файлу"]
            }
        }

        var displayName: String {
            switch self {
            case .voice: String(localized: "Voice")
            case .translation: String(localized: "Translation")
            case .meeting: String(localized: "Meeting")
            case .meetingTranslation: String(localized: "Meeting Translation")
            case .fileTranscription: String(localized: "File Transcription")
            }
        }

        var iconName: String {
            switch self {
            case .voice: "mic.fill"
            case .translation: "globe"
            case .meeting: "person.3.fill"
            case .meetingTranslation: "captions.bubble.fill"
            case .fileTranscription: "doc.fill"
            }
        }

        var shortPrefix: String {
            switch self {
            case .voice: "Transcribe"
            case .translation: "Translate"
            case .meeting: "Meeting"
            case .meetingTranslation: "Meeting Translate"
            case .fileTranscription: "File"
            }
        }

        var clipboardCopyBehavior: ClipboardCopyBehavior {
            switch self {
            case .voice, .translation, .fileTranscription:
                .cleaned
            case .meeting, .meetingTranslation:
                .raw
            }
        }

        var brandColor: Color {
            switch self {
            case .voice: Color("BrandAccentDeep")
            case .translation: .teal
            case .meeting: .orange
            case .meetingTranslation: .blue
            case .fileTranscription: .brown
            }
        }

        var isMeetingLike: Bool {
            switch self {
            case .meeting, .meetingTranslation:
                true
            case .voice, .translation, .fileTranscription:
                false
            }
        }

        var usesTranslatedStatusWhenSavedWithText: Bool {
            switch self {
            case .translation, .meetingTranslation:
                true
            case .voice, .meeting, .fileTranscription:
                false
            }
        }
    }

    enum ProcessingStatus: String, Codable {
        case unprocessed
        case processing
        case transcribed
        case translated
        case failed
        /// Audio was recovered from an interrupted session and one or more chunks
        /// were unreadable. The reported duration reflects only the intact chunks.
        case partiallyRecovered
        /// Capture is actively writing; library row exists without durable audio yet.
        case recording
        /// Capture interrupted; in-progress audio awaits Process / Save / Discard.
        case needsRecovery

        var displayName: String {
            switch self {
            case .unprocessed: String(localized: "Unprocessed")
            case .processing: String(localized: "Processing")
            case .transcribed: String(localized: "Transcribed")
            case .translated: String(localized: "Translated")
            case .failed: String(localized: "Failed")
            case .partiallyRecovered: String(localized: "Partially Recovered")
            case .recording: String(localized: "Recording")
            case .needsRecovery: String(localized: "Needs Processing")
            }
        }

        var isInProgressCapture: Bool {
            switch self {
            case .recording, .needsRecovery: true
            default: false
            }
        }
    }
}

struct CalendarFilterOption: Equatable {
    let id: String
    let title: String
    let colorRGB: UInt32?
}

extension Recording {
    /// Library search: names, descriptions and source details, the linked meeting's title, agenda,
    /// place, calendar and people (names and emails), and every transcript version.
    func matchesSearch(_ query: String) -> Bool {
        Self.searchableText(searchableText, matches: query)
    }

    /// Every searchable field, lowercased and joined once so the library can cache it
    /// instead of rebuilding transcripts on each keystroke.
    var searchableText: String {
        let meeting = calendarMeeting
        let fields: [String?] = [displayTitle, libraryDisplayName, description, sourceFileName,
                                 remoteSource?.channelName, remoteSource?.description,
                                 meeting?.title, meeting?.notes, meeting?.location, meeting?.calendarTitle, project]
            + (meeting?.attendees ?? []).flatMap { [$0.name, $0.email] }
            + (tags ?? []).map(Optional.some) + (people ?? []).map(Optional.some)
            + (speakerNames.map { Array($0.values) } ?? []).map(Optional.some)
            + resolvedTranscriptHistory.map(\.text)
        // NUL separator keeps a query from matching across two fields.
        return fields.compactMap { $0?.lowercased() }.joined(separator: "\u{0}")
    }

    static func searchableText(_ text: String, matches query: String) -> Bool {
        let query = query.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        return query.isEmpty || text.contains(query)
    }

    /// No calendar chosen shows every recording; otherwise only recordings linked to a chosen calendar.
    func matchesCalendars(_ calendarIDs: Set<String>) -> Bool {
        calendarIDs.isEmpty || calendarMeeting.map { calendarIDs.contains($0.calendarID) } == true
    }

    static func calendarFilterOptions(_ recordings: [Recording]) -> [CalendarFilterOption] {
        var options: [String: CalendarFilterOption] = [:]
        for meeting in recordings.compactMap(\.calendarMeeting) where options[meeting.calendarID] == nil {
            options[meeting.calendarID] = CalendarFilterOption(id: meeting.calendarID,
                                                               title: meeting.calendarTitle ?? String(localized: "Calendar"),
                                                               colorRGB: meeting.calendarColorRGB)
        }
        return options.values.sorted { $0.title.localizedStandardCompare($1.title) == .orderedAscending }
    }
}

/// The numbers Overview needs from one recording, without its text or audio. Rows of
/// recordings that were deleted (by retention or by hand) or never saved because retention
/// is "Never" are kept: deletion and retention govern content, the stats always count.
struct UsageStatRow: Codable, Equatable {
    let id: UUID
    let createdAt: Date
    let type: Recording.RecordingType
    let durationSeconds: TimeInterval
    let wordCount: Int
    let isYouTube: Bool
    let hasReadableTranscript: Bool

    /// The two numbers a transcript gives a row. Kept apart so the library can reuse them while the
    /// text is unchanged (`RecordingDerivedCache`); this file is also built into the CLI.
    struct TextStats: Equatable, Sendable {
        let wordCount: Int
        let hasReadableTranscript: Bool
    }

    /// The one definition of a transcript's word count and "has readable text".
    static func textStats(_ transcriptionText: String?) -> TextStats {
        TextStats(
            wordCount: transcriptionText?.split(whereSeparator: \.isWhitespace).count ?? 0,
            hasReadableTranscript: !(transcriptionText?.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ?? true)
        )
    }

    init(recording: Recording) {
        self.init(recording: recording, textStats: Self.textStats(recording.transcriptionText))
    }

    /// `textStats` must be the stats of this recording's current transcript, computed now or reused.
    init(recording: Recording, textStats: TextStats) {
        self.init(id: recording.id, createdAt: recording.createdAt, type: recording.type,
                  durationSeconds: recording.durationSeconds, textStats: textStats,
                  isYouTube: recording.isYouTubeVideo)
    }

    init(id: UUID, createdAt: Date, type: Recording.RecordingType, durationSeconds: TimeInterval,
         transcriptionText: String?, isYouTube: Bool) {
        self.init(id: id, createdAt: createdAt, type: type, durationSeconds: durationSeconds,
                  textStats: Self.textStats(transcriptionText), isYouTube: isYouTube)
    }

    private init(id: UUID, createdAt: Date, type: Recording.RecordingType, durationSeconds: TimeInterval,
                 textStats: TextStats, isYouTube: Bool) {
        self.id = id
        self.createdAt = createdAt
        self.type = type
        self.durationSeconds = durationSeconds
        wordCount = textStats.wordCount
        self.isYouTube = isYouTube
        hasReadableTranscript = textStats.hasReadableTranscript
    }
}

struct RecordingStatistics {
    let recordingCount: Int
    let totalDurationSeconds: TimeInterval
    let voiceDurationSeconds: TimeInterval
    let translationDurationSeconds: TimeInterval
    let meetingDurationSeconds: TimeInterval
    let importedFileDurationSeconds: TimeInterval
    let youtubeDurationSeconds: TimeInterval
    let transcribedWordCount: Int
    let mediaTimeSavedSeconds: TimeInterval

    private let typingWordCount: Int
    private let typingDurationSeconds: TimeInterval

    init(recordings: [Recording]) {
        self.init(rows: recordings.map(UsageStatRow.init(recording:)))
    }

    init(rows: [UsageStatRow]) {
        recordingCount = rows.count
        totalDurationSeconds = rows.reduce(0) { $0 + $1.durationSeconds }
        voiceDurationSeconds = rows.filter { $0.type == .voice }.reduce(0) { $0 + $1.durationSeconds }
        translationDurationSeconds = rows.filter { $0.type == .translation }.reduce(0) { $0 + $1.durationSeconds }
        meetingDurationSeconds = rows.filter(\.type.isMeetingLike).reduce(0) { $0 + $1.durationSeconds }
        importedFileDurationSeconds = rows
            .filter { $0.type == .fileTranscription && !$0.isYouTube }
            .reduce(0) { $0 + $1.durationSeconds }
        youtubeDurationSeconds = rows
            .filter { $0.type == .fileTranscription && $0.isYouTube }
            .reduce(0) { $0 + $1.durationSeconds }
        transcribedWordCount = rows.reduce(0) { $0 + $1.wordCount }

        let typingRows = rows.filter { $0.type != .fileTranscription }
        typingWordCount = typingRows.reduce(0) { $0 + $1.wordCount }
        typingDurationSeconds = typingRows.reduce(0) { $0 + $1.durationSeconds }
        mediaTimeSavedSeconds = rows
            .filter { $0.type == .fileTranscription && $0.hasReadableTranscript }
            .reduce(0) { $0 + $1.durationSeconds }
    }

    func typingTimeSavedSeconds(wordsPerMinute: Double) -> TimeInterval {
        let typingTime = Double(typingWordCount) / max(wordsPerMinute, 1) * 60
        return max(typingTime - typingDurationSeconds, 0)
    }

    func totalTimeSavedSeconds(wordsPerMinute: Double) -> TimeInterval {
        typingTimeSavedSeconds(wordsPerMinute: wordsPerMinute) + mediaTimeSavedSeconds
    }

}
