import CryptoKit
@testable import Diduny
import XCTest

/// MEET-1: over a 3-hour synthetic meeting the cached text stays byte-identical to the full rebuild, and the
/// work per batch stays flat.
@MainActor
final class LiveTranscriptReplayTests: XCTestCase {
    private func digest(_ text: String) -> SHA256.Digest { SHA256.hash(data: Data(text.utf8)) }

    func testThreeHourReplayMatchesTheReference() {
        let store = LiveTranscriptStore()
        let steps = MeetingReplayGenerator.threeHours()
        var batches = 0
        var compared = 0
        var sinceEvent = 0
        for step in steps {
            step.apply(to: store)
            batches += 1
            if case .tokens = step { sinceEvent += 1 } else { sinceEvent = 0 }
            // Every 5th batch, and every batch right after a boundary, a commit or a label switch.
            guard batches % 5 == 0 || sinceEvent <= 1 else { continue }
            let reference = ReferenceLiveTranscript.finalText(store)
            if batches % 100 == 0 {
                XCTAssertEqual(store.finalTranscriptText, reference, "batch \(batches)")
            } else {
                XCTAssertEqual(digest(store.finalTranscriptText), digest(reference), "batch \(batches)")
            }
            XCTAssertEqual(store.hasFinalText, !reference.isEmpty, "batch \(batches)")
            compared += 1
        }
        XCTAssertEqual(store.finalTranscriptText, ReferenceLiveTranscript.finalText(store))
        // A long meeting: ≈ 1 800 turns, fewer segments because a speaker's next turn may join the same segment.
        XCTAssertGreaterThan(store.segments.count, 1000)
        XCTAssertGreaterThan(compared, steps.count / 6)
    }

    func testWorkStaysFlat() {
        let store = LiveTranscriptStore()
        let steps = MeetingReplayGenerator.threeHours()
        let before = LiveTranscriptStore.blockBuilds
        for step in steps {
            step.apply(to: store)
            _ = store.finalTranscriptText
            _ = store.finalTranscriptText
        }
        let builds = LiveTranscriptStore.blockBuilds - before
        // Each closed segment once, plus once more after each of the 2 label switches, plus the last segment per read.
        XCTAssertLessThanOrEqual(builds, store.segments.count * 3 + steps.count)
        let settled = LiveTranscriptStore.blockBuilds
        _ = store.finalTranscriptText
        XCTAssertEqual(LiveTranscriptStore.blockBuilds, settled, "a second read without a change builds nothing")
    }

    func testOverlayStringsMatchTheReferenceOverTheReplay() {
        let store = LiveDictationOverlayStore()
        store.reset(mode: .meeting)
        store.phase = .recording
        let steps = MeetingReplayGenerator.threeHours()
        var copiedSettled: String?
        var copiedTail: String?
        for (index, step) in steps.enumerated() {
            step.apply(to: store)
            guard index % 97 == 0 else { continue }
            let display = ReferenceLiveTranscript.displayText(store)
            XCTAssertEqual(store.displayText, display, "step \(index)")
            XCTAssertEqual(store.hasText, !display.isEmpty || store.untranslatedTail != nil, "step \(index)")
            let since = copiedSettled.map { Self.text(display, after: $0) } ?? display
            XCTAssertEqual(store.hasNewSinceCopy, !since.isEmpty && since != copiedTail, "step \(index)")
            XCTAssertEqual(store.hasNewSinceCopy, !since.isEmpty && since != copiedTail, "memo answers the same")
            if index % (97 * 20) == 0 {
                store.markCopied()
                let final = ReferenceLiveTranscript.finalText(store.meetingTranscript)
                let settled = final.isEmpty ? store.bestText(includeProvisional: false) : final
                copiedSettled = settled
                copiedTail = Self.text(display, after: settled)
                XCTAssertFalse(store.hasNewSinceCopy)
            }
        }
    }

    private static func text(_ text: String, after settled: String) -> String {
        guard text.hasPrefix(settled) else { return text }
        return String(text.dropFirst(settled.count)).trimmingCharacters(in: .whitespacesAndNewlines)
    }
}
