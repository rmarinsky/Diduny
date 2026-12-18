@testable import Diduny
import Testing

/// MEET-1: rows keep their ids while later turns arrive; `make` is `rows` without the ids.
@MainActor
struct MeetingTranscriptRowsTests {
    private func turns(_ count: Int) -> [MeetingTranscriptLines.Turn] {
        (0..<count).map { .init(speaker: String($0 % 3 + 1), text: "turn \($0)", id: "id-\($0)") }
    }

    @Test func idsAreUniqueAndStable() {
        let marker = MeetingSwitchMarker(kind: .switched(from: .live(.whisper), to: .live(.didunyCloud)), elapsed: 60,
                                         afterTurnCount: 50, gapStart: 58, gapEnd: 60)
        let first = MeetingTranscriptLines.rows(turns: turns(100), speakerLabels: true, markers: [marker])
        #expect(Set(first.map(\.id)).count == first.count)
        let later = MeetingTranscriptLines.rows(turns: turns(1100), speakerLabels: true, markers: [marker])
        #expect(Set(later.map(\.id)).count == later.count)
        #expect(Array(later.prefix(first.count)) == first)
        #expect(MeetingTranscriptLines.make(turns: turns(1100), speakerLabels: true, markers: [marker]) == later.map(\.line))
        #expect(later.map(\.line) == ReferenceLiveTranscript.lines(turns: turns(1100), speakerLabels: true, markers: [marker]))
    }

    @Test func storeRowsAreBuiltOncePerChange() {
        let store = LiveDictationOverlayStore()
        store.reset(mode: .meeting)
        store.processTokens([RealtimeToken(text: " one", isFinal: true, speaker: "1")])
        let rows = store.meetingRows
        #expect(store.meetingRows == rows)
        #expect(store.meetingLines == rows.map(\.line))
        store.processTokens([RealtimeToken(text: " two", isFinal: false, speaker: "2")])
        let more = store.meetingRows
        #expect(more.count == rows.count + 2)
        #expect(Array(more.prefix(rows.count)) == rows)
        #expect(more.last?.id == "text-provisional")
    }
}
