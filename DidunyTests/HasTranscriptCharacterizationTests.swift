@testable import Diduny
import XCTest

/// LIB-2 safety net: "has a transcript" is exactly "the transcript text is non-empty", on fixture rows and
/// edge cases. Passes before LIB-2 (it uses only `displayTranscriptText`).
@MainActor
final class HasTranscriptCharacterizationTests: XCTestCase {
    static func edgeRows() -> [Recording] {
        let segment = TimedTranscriptSegment(startMilliseconds: 1000, speaker: "1", text: "")
        return [nil, "", " ", "\n\t", "word", "two words"].flatMap { text -> [Recording] in
            [nil, [], [segment]].map { segments in
                Recording(id: UUID(), createdAt: Date(), type: .meeting, audioFileName: "a.m4a", durationSeconds: 1,
                          fileSizeBytes: 0, status: .transcribed, transcriptionText: text, sourceDevice: nil,
                          transcriptSegments: segments)
            }
        }
    }

    func test_hasTranscript_definition_onFixture() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("HasTranscript-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: dir) }
        try LibraryFixture.write(into: dir, recordings: 200, seed: 5)
        let rows = try XCTUnwrap(LibraryDatabase.readRecordings(in: dir)) + Self.edgeRows()
        for row in rows {
            XCTAssertEqual(row.displayTranscriptText != nil, !(row.transcriptionText?.isEmpty ?? true))
        }
    }

    /// The row's Copy button puts exactly the shown transcript on the clipboard (spec LIB-2 §3).
    func test_rowCopyText_isDisplayText() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("HasTranscriptCopy-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: dir) }
        try LibraryFixture.write(into: dir, recordings: 200, seed: 5)
        let rows = try XCTUnwrap(LibraryDatabase.readRecordings(in: dir)) + Self.edgeRows()
        for row in rows {
            switch RecordingRowView.primaryAction(for: row) {
            case .hidden:
                XCTAssertTrue([.processing, .recording, .needsRecovery].contains(row.status))
            case .transcribe:
                XCTAssertNil(row.displayTranscriptText)
            case .copy:
                // LIB-2: the action carries no text; Copy builds it at press time with `copyText(for:)`.
                XCTAssertEqual(RecordingRowView.copyText(for: row), row.displayTranscriptText)
            }
        }
    }
}

/// LIB-2 fix: the row action builds no text; Copy builds it when pressed.
@MainActor
final class HasTranscriptTests: XCTestCase {
    func test_hasDisplayTranscript_matchesDisplayText() {
        for row in HasTranscriptCharacterizationTests.edgeRows() {
            XCTAssertEqual(row.hasDisplayTranscript, row.displayTranscriptText != nil)
            let action = RecordingRowView.primaryAction(for: row)
            XCTAssertEqual(action == .copy, row.displayTranscriptText != nil)
            if action == .copy { XCTAssertEqual(RecordingRowView.copyText(for: row), row.displayTranscriptText) }
        }
    }

    func test_primaryAction_buildsNoText() {
        let segments = (0 ..< 5000).map {
            TimedTranscriptSegment(startMilliseconds: $0 * 1000, speaker: "\($0 % 3)", text: "Segment number \($0) with some words")
        }
        let row = Recording(id: UUID(), createdAt: Date(), type: .meeting, audioFileName: "a.m4a", durationSeconds: 5000,
                            fileSizeBytes: 0, status: .transcribed, transcriptionText: "text", sourceDevice: nil,
                            transcriptSegments: segments)
        let clock = ContinuousClock()
        let elapsed = clock.measure {
            for _ in 0 ..< 1000 { XCTAssertEqual(RecordingRowView.primaryAction(for: row), .copy) }
        }
        // Rendering 5 000 segments takes milliseconds; 1 000 such renders would take seconds.
        XCTAssertLessThan(elapsed, .milliseconds(200))
    }
}
