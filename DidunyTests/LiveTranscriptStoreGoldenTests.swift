import CryptoKit
@testable import Diduny
import XCTest

/// MEET-1 safety net: the saved meeting text and the panel's copy strings, batch by batch, against the
/// formulas before MEET-1 (`ReferenceLiveTranscript`).
@MainActor
final class LiveTranscriptStoreGoldenTests: XCTestCase {
    /// SHA-256 over `finalTranscriptText` after every step of the 30-minute meeting, recorded before MEET-1.
    static let goldenSHA256 = "73ff33132118e6d0b20b45d19e79cfb2d9aaee5ca837c77c25748f24182b6ce0"

    func testFinalTextMatchesTheReferenceAfterEveryBatch() {
        let store = LiveTranscriptStore()
        var hash = SHA256()
        var batches = 0
        for step in MeetingReplayGenerator.thirtyMinutes() {
            step.apply(to: store)
            let text = store.finalTranscriptText
            XCTAssertEqual(text, ReferenceLiveTranscript.finalText(store), "batch \(batches)")
            hash.update(data: Data(text.utf8))
            batches += 1
        }
        let digest = hash.finalize().map { String(format: "%02x", $0) }.joined()
        print("[MEET-1 golden] batches=\(batches) segments=\(store.segments.count) words=\(store.wordCount) sha256=\(digest)")
        let text = store.finalTranscriptText
        XCTAssertGreaterThan(store.segments.count, 200, "300 turns; a speaker who talks again merges into one segment")
        XCTAssertEqual(digest, Self.goldenSHA256, "captured on the code before MEET-1")
        XCTAssertTrue(text.hasPrefix("[00:00] "))
        XCTAssertFalse(text.contains("Speaker"), "labels are off after the toggle")
        XCTAssertFalse(text.hasSuffix(" "))
    }

    func testSpeakerLabelsChangeTheWholeText() {
        let store = LiveTranscriptStore()
        store.processTokens([RealtimeToken(text: " hello", isFinal: true, speaker: "1", startMs: 61000)])
        store.processTokens([RealtimeToken(text: " there", isFinal: true, speaker: nil, startMs: 62000)])
        XCTAssertEqual(store.finalTranscriptText, "[01:01] Speaker 1: hello\n\n[01:02] Unknown: there")
        store.speakerLabels = false
        XCTAssertEqual(store.finalTranscriptText, "[01:01] hello\n\n[01:02] there")
        store.processTokens([RealtimeToken(text: " unfinished", isFinal: false, speaker: "2")])
        XCTAssertEqual(store.finalTranscriptText, "[01:01] hello\n\n[01:02] there")
        store.reset()
        XCTAssertEqual(store.finalTranscriptText, "")
    }

    func testOverlayCopyStringsGolden() {
        let store = LiveDictationOverlayStore()
        store.reset(mode: .meeting)
        store.phase = .recording
        let steps = MeetingReplayGenerator.thirtyMinutes()
        let points = Set((1...10).map { $0 * steps.count / 11 })
        var copiedSettled: String?
        var copiedTail: String?
        var checked = 0
        for (index, step) in steps.enumerated() {
            step.apply(to: store)
            guard points.contains(index) else { continue }
            checked += 1
            let display = ReferenceLiveTranscript.displayText(store)
            XCTAssertEqual(store.displayText, display, "point \(checked)")
            XCTAssertEqual(store.hasText, !display.isEmpty || store.untranslatedTail != nil)
            let since = copiedSettled.map { Self.text(display, after: $0) } ?? display
            XCTAssertEqual(store.textSinceCopy, since, "point \(checked)")
            XCTAssertEqual(store.hasNewSinceCopy, !since.isEmpty && since != copiedTail, "point \(checked)")
            if checked == 3 || checked == 7 {
                store.markCopied()
                let final = ReferenceLiveTranscript.finalText(store.meetingTranscript)
                let settled = final.isEmpty ? store.bestText(includeProvisional: false) : final
                copiedSettled = settled
                copiedTail = Self.text(display, after: settled)
                XCTAssertFalse(store.hasNewSinceCopy, "right after a copy nothing is new")
            }
        }
        XCTAssertEqual(checked, 10)
    }

    private static func text(_ text: String, after settled: String) -> String {
        guard text.hasPrefix(settled) else { return text }
        return String(text.dropFirst(settled.count)).trimmingCharacters(in: .whitespacesAndNewlines)
    }
}
