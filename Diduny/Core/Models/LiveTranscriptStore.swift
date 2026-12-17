import Foundation
import Observation
import os

@Observable
@MainActor
final class LiveTranscriptStore {
    let createdAt = Date()
    /// Written only here (MEET-1): the cached text below relies on it.
    private(set) var segments: [TranscriptSegment] = [] {
        didSet {
            finalTextRevision &+= 1
            revision &+= 1
        }
    }

    var provisionalText: String = "" {
        didSet { revision &+= 1 }
    }

    var provisionalSpeaker: String? {
        didSet { revision &+= 1 }
    }

    var isActive: Bool = false
    var connectionStatus: RealtimeConnectionStatus = .disconnected
    /// False for engines without diarization: lines carry no "Unknown" speaker label.
    var speakerLabels = true {
        didSet {
            invalidateFinalText()
            finalTextRevision &+= 1
            revision &+= 1
        }
    }

    private var forceNewSegmentForNextFinalToken = false

    /// Changes whenever anything the live panel reads changes: segments, the provisional text or speaker,
    /// speaker labels (MEET-1).
    private(set) var revision = 0
    /// Changes when the saved text can change: segments or speaker labels, not provisional-only batches.
    private(set) var finalTextRevision = 0

    // The final text, built once per segment (MEET-1). Only the last segment can still grow; the blocks of
    // the segments before it never change while a later segment exists.
    @ObservationIgnored private var closedBlocks = ""
    @ObservationIgnored private var closedCount = 0
    @ObservationIgnored private var finalTextMemo: (revision: Int, text: String)?
    /// A segment before the last one has text (so the final text is not empty).
    @ObservationIgnored private var closedHasText = false

    #if DEBUG
        /// Blocks formatted so far, for tests.
        nonisolated(unsafe) static var blockBuilds = 0
    #endif

    private(set) var wordCount: Int = 0
    private var _provisionalWordCount: Int = 0

    /// The saved transcript: every segment with text as "[mm:ss] Speaker n: text", blank lines between.
    /// Same bytes as building it from all segments on each read; cached per `finalTextRevision`.
    var finalTranscriptText: String {
        let current = finalTextRevision
        if let finalTextMemo, finalTextMemo.revision == current { return finalTextMemo.text }
        let closedEnd = max(0, segments.count - 1)
        if closedCount > closedEnd { invalidateFinalText() }
        while closedCount < closedEnd {
            closedBlocks += block(segments[closedCount])
            closedCount += 1
        }
        let text = (closedBlocks + (segments.last.map(block) ?? "")).trimmingCharacters(in: .whitespacesAndNewlines)
        finalTextMemo = (current, text)
        return text
    }

    /// Whether `finalTranscriptText` is not empty, without building it.
    var hasFinalText: Bool {
        guard let last = segments.last else { return false }
        return closedHasText || !last.text.trimmingCharacters(in: .whitespaces).isEmpty
    }

    /// One segment's part of the final text (the loop body before MEET-1).
    private func block(_ segment: TranscriptSegment) -> String {
        #if DEBUG
            Self.blockBuilds += 1
        #endif
        let text = segment.text.trimmingCharacters(in: .whitespaces)
        guard !text.isEmpty else { return "" }
        guard speakerLabels else { return "[\(segment.timestamp)] \(text)\n\n" }
        let speakerLabel = segment.speaker.map { "Speaker \($0)" } ?? "Unknown"
        return "[\(segment.timestamp)] \(speakerLabel): \(text)\n\n"
    }

    private func invalidateFinalText() {
        closedBlocks = ""
        closedCount = 0
        finalTextMemo = nil
    }

    /// A new segment closes the one before it.
    private func appendSegment(_ segment: TranscriptSegment) {
        if let last = segments.last, !last.text.trimmingCharacters(in: .whitespaces).isEmpty { closedHasText = true }
        segments.append(segment)
    }

    // MARK: - Process Tokens

    func processTokens(_ tokens: [RealtimeToken]) {
        let finalTokens = tokens.filter(\.isFinal)
        let nonFinalTokens = tokens.filter { !$0.isFinal }

        // Append final tokens to segments
        for token in finalTokens {
            appendFinalToken(token)
        }

        // Update provisional text and word count
        if !nonFinalTokens.isEmpty {
            let newText = nonFinalTokens.map(\.text).joined()
            let newCount = newText.split(separator: " ").filter { !$0.isEmpty }.count
            wordCount += newCount - _provisionalWordCount
            _provisionalWordCount = newCount
            provisionalText = newText
            provisionalSpeaker = nonFinalTokens.first?.speaker
        } else if !finalTokens.isEmpty {
            wordCount -= _provisionalWordCount
            _provisionalWordCount = 0
            provisionalText = ""
            provisionalSpeaker = nil
        }
    }

    private func appendFinalToken(_ token: RealtimeToken) {
        wordCount += token.text.split(separator: " ").filter { !$0.isEmpty }.count
        if forceNewSegmentForNextFinalToken {
            forceNewSegmentForNextFinalToken = false
            let segment = TranscriptSegment(
                speaker: token.speaker,
                tokens: [token],
                startMs: token.startMs
            )
            appendSegment(segment)
            return
        }

        // If current segment has same speaker, append
        if let lastIndex = segments.indices.last,
           segments[lastIndex].speaker == token.speaker
        {
            segments[lastIndex].append(token)
        } else {
            // New speaker or first segment
            let segment = TranscriptSegment(
                speaker: token.speaker,
                tokens: [token],
                startMs: token.startMs
            )
            appendSegment(segment)
        }
    }

    func markSegmentBoundary() {
        guard !segments.isEmpty else { return }
        forceNewSegmentForNextFinalToken = true
    }

    /// At a cut: text still provisional stays as a turn, so the next engine cannot replace it (C6).
    func commitProvisional() {
        guard !provisionalText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return }
        wordCount -= _provisionalWordCount
        _provisionalWordCount = 0
        appendFinalToken(RealtimeToken(text: provisionalText, isFinal: true, speaker: provisionalSpeaker))
        provisionalText = ""
        provisionalSpeaker = nil
    }

    // MARK: - Reset

    func reset() {
        closedHasText = false
        invalidateFinalText()
        segments = []
        provisionalText = ""
        provisionalSpeaker = nil
        wordCount = 0
        _provisionalWordCount = 0
        isActive = false
        connectionStatus = .disconnected
        forceNewSegmentForNextFinalToken = false
    }
}
