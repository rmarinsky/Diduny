import Foundation
@testable import Diduny

/// A deterministic synthetic meeting (MEET-1): turns of 2–4 speakers plus nil, each sent as provisional
/// snapshots, then final batches; segment boundaries, `commitProvisional` and speaker-label switches.
struct MeetingReplayGenerator {
    enum Step {
        case tokens([RealtimeToken])
        case boundary
        case commit
        case speakerLabels(Bool)
    }

    /// SplitMix64: the same steps on every run.
    struct Random {
        var state: UInt64
        mutating func next() -> UInt64 {
            state &+= 0x9E37_79B9_7F4A_7C15
            var z = state
            z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
            z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
            return z ^ (z >> 31)
        }

        mutating func int(_ range: ClosedRange<Int>) -> Int {
            range.lowerBound + Int(next() % UInt64(range.count))
        }

        mutating func chance(_ percent: Int) -> Bool { int(0...99) < percent }
    }

    static let english = ["the", "plan", "for", "next", "week", "is", "ready", "we", "ship", "on", "Friday", "budget",
                          "review", "design", "customer", "call", "notes", "action", "item", "owner", "today", "later"]
    static let ukrainian = ["план", "на", "тиждень", "готовий", "реліз", "у", "пʼятницю", "бюджет", "дизайн", "клієнт"]

    /// - Parameters:
    ///   - turns: number of turns; words per turn average `wordsPerTurn`.
    ///   - commits: turns after whose provisional batches `commitProvisional` runs.
    ///   - toggles: (turn index, value) for `speakerLabels`.
    static func steps(seed: UInt64, turns: Int, speakers: Int, wordsPerTurn: ClosedRange<Int>, boundaryPercent: Int,
                      nilSpeakerPercent: Int = 5, ukrainianPercent: Int = 10, commits: Set<Int>, toggles: [Int: Bool]) -> [Step] {
        var random = Random(state: seed)
        var steps: [Step] = []
        var clockMs = 0
        for turn in 0..<turns {
            if let value = toggles[turn] { steps.append(.speakerLabels(value)) }
            let speaker: String? = random.chance(nilSpeakerPercent) ? nil : String(random.int(1...speakers))
            let vocabulary = random.chance(ukrainianPercent) ? ukrainian : english
            let words = (0..<random.int(wordsPerTurn)).map { _ in vocabulary[random.int(0...(vocabulary.count - 1))] }
            // Provisional snapshots: the whole unfinished text each time, like the proxy.
            let provisionalBatches = random.int(3...6)
            for batch in 1...provisionalBatches {
                let count = max(1, words.count * batch / (provisionalBatches + 1))
                let text = words.prefix(count).map { " " + $0 }.joined()
                steps.append(.tokens([RealtimeToken(text: text, isFinal: false, speaker: speaker, startMs: clockMs)]))
            }
            if commits.contains(turn) { steps.append(.commit) }
            // Final batches: the words split into 1–3 parts, with a whitespace-only token now and then.
            let finalBatches = min(words.count, random.int(1...3))
            var start = 0
            for batch in 0..<finalBatches {
                let end = batch == finalBatches - 1 ? words.count : start + words.count / finalBatches
                var tokens = words[start..<end].enumerated().map { offset, word in
                    RealtimeToken(text: (start + offset == 0 && turn % 7 == 0 ? "" : " ") + word + (offset % 9 == 8 ? " " : ""),
                                  isFinal: true, speaker: speaker, startMs: clockMs + (start + offset) * 400)
                }
                if random.chance(10) { tokens.append(RealtimeToken(text: "  ", isFinal: true, speaker: speaker, startMs: clockMs)) }
                start = end
                steps.append(.tokens(tokens))
            }
            clockMs += words.count * 400 + 300
            if random.chance(boundaryPercent) { steps.append(.boundary) }
        }
        return steps
    }

    /// The 30-minute meeting of the MEET-1 safety net.
    static func thirtyMinutes() -> [Step] {
        steps(seed: 42, turns: 300, speakers: 3, wordsPerTurn: 8...22, boundaryPercent: 15,
              commits: [40, 150, 260], toggles: [295: false])
    }

    /// The 3-hour meeting of the MEET-1 fix tests.
    static func threeHours() -> [Step] {
        steps(seed: 7, turns: 1800, speakers: 4, wordsPerTurn: 8...22, boundaryPercent: 30,
              commits: [300, 900, 1500], toggles: [1200: false, 1500: true])
    }
}

/// Today's (pre MEET-1) formulas, copied verbatim, as the reference the shipped code is compared against.
enum ReferenceLiveTranscript {
    static func finalText(_ segments: [TranscriptSegment], speakerLabels: Bool) -> String {
        var result = ""
        for segment in segments {
            let text = segment.text.trimmingCharacters(in: .whitespaces)
            guard !text.isEmpty else { continue }

            guard speakerLabels else {
                result += "[\(segment.timestamp)] \(text)\n\n"
                continue
            }
            let speakerLabel = segment.speaker.map { "Speaker \($0)" } ?? "Unknown"
            result += "[\(segment.timestamp)] \(speakerLabel): \(text)\n\n"
        }
        return result.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    @MainActor
    static func finalText(_ store: LiveTranscriptStore) -> String {
        finalText(store.segments, speakerLabels: store.speakerLabels)
    }

    /// `LiveDictationOverlayStore.displayText` in meeting mode, from the reference final text.
    @MainActor
    static func displayText(_ store: LiveDictationOverlayStore) -> String {
        let structuredText = finalText(store.meetingTranscript)
        guard !structuredText.isEmpty else { return store.visibleText }
        let provisional = store.meetingTranscript.provisionalText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !provisional.isEmpty else { return structuredText }
        let speaker = store.meetingTranscript.provisionalSpeaker.map { "Speaker \($0): " } ?? ""
        return "\(structuredText)\n\n\(speaker)\(provisional)"
    }

    /// `make` before MEET-1.
    static func lines(turns: [MeetingTranscriptLines.Turn], speakerLabels: Bool, markers: [MeetingSwitchMarker] = [],
                      translateMeeting: Bool = false) -> [MeetingTranscriptLines.Line] {
        var lines: [MeetingTranscriptLines.Line] = []
        var lastSpeaker: String?
        func addMarkers(where isDue: (MeetingSwitchMarker) -> Bool) {
            for marker in markers where isDue(marker) {
                lines.append(.marker(MeetingSwitchText.marker(marker, translateMeeting: translateMeeting)))
                if let note = MeetingSwitchText.gapNote(marker) { lines.append(.note(note)) }
            }
        }
        for (index, turn) in turns.enumerated() {
            addMarkers { $0.afterTurnCount == index }
            let text = turn.text.trimmingCharacters(in: .whitespaces)
            guard !text.isEmpty else { continue }
            if speakerLabels, let speaker = turn.speaker, speaker != lastSpeaker {
                lines.append(.speaker(MeetingTranscriptLines.label(speaker)))
                lastSpeaker = speaker
            }
            lines.append(.text(text))
        }
        addMarkers { $0.afterTurnCount >= turns.count }
        return lines
    }
}

extension MeetingReplayGenerator.Step {
    @MainActor
    func apply(to store: LiveTranscriptStore) {
        switch self {
        case let .tokens(tokens): store.processTokens(tokens)
        case .boundary: store.markSegmentBoundary()
        case .commit: store.commitProvisional()
        case let .speakerLabels(value): store.speakerLabels = value
        }
    }

    @MainActor
    func apply(to store: LiveDictationOverlayStore) {
        switch self {
        case let .tokens(tokens): store.processTokens(tokens)
        case .boundary: store.markSegmentBoundary()
        case .commit: store.commitProvisional()
        case let .speakerLabels(value): store.meetingTranscript.speakerLabels = value
        }
    }
}
