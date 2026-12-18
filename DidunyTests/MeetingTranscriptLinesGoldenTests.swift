@testable import Diduny
import Testing

/// MEET-1 safety net: the meeting panel's lines, against `make` before MEET-1.
struct MeetingTranscriptLinesGoldenTests {
    private typealias Turn = MeetingTranscriptLines.Turn

    private func marker(after turns: Int, gap: Bool = false) -> MeetingSwitchMarker {
        MeetingSwitchMarker(kind: .switched(from: .live(.whisper), to: .live(.didunyCloud)), elapsed: 382,
                            afterTurnCount: turns, gapStart: gap ? 380 : nil, gapEnd: gap ? 382 : nil)
    }

    @Test("same speaker twice gives one label; nil speaker and labels off give none")
    func labels() {
        let turns = [Turn(speaker: "1", text: "one"), Turn(speaker: "1", text: "two"), Turn(speaker: nil, text: "three"),
                     Turn(speaker: "2", text: " four ")]
        #expect(MeetingTranscriptLines.make(turns: turns, speakerLabels: true) == [
            .speaker("Speaker 1"), .text("one"), .text("two"), .text("three"), .speaker("Speaker 2"), .text("four"),
        ])
        #expect(MeetingTranscriptLines.make(turns: turns, speakerLabels: false) == [.text("one"), .text("two"), .text("three"), .text("four")])
    }

    @Test("markers at the start, the middle and the end, a gap note, a whitespace-only turn skipped")
    func markers() {
        let turns = [Turn(speaker: "1", text: "a"), Turn(speaker: "1", text: "   "), Turn(speaker: "2", text: "b")]
        let markers = [marker(after: 0), marker(after: 1, gap: true), marker(after: 3)]
        for labels in [true, false] {
            let shipped = MeetingTranscriptLines.make(turns: turns, speakerLabels: labels, markers: markers)
            #expect(shipped == ReferenceLiveTranscript.lines(turns: turns, speakerLabels: labels, markers: markers))
            #expect(shipped.filter { if case .marker = $0 { true } else { false } }.count == 3)
        }
        #expect(MeetingTranscriptLines.make(turns: turns, speakerLabels: true, markers: markers, translateMeeting: true)
            == ReferenceLiveTranscript.lines(turns: turns, speakerLabels: true, markers: markers, translateMeeting: true))
    }
}
