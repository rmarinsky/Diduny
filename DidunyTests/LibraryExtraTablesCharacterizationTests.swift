@testable import Diduny
import XCTest

/// LIB-3 safety net (C1): today's reader and writer of `library.sqlite` work on a file that holds tables and
/// triggers they do not know. Passes before LIB-3: SQLite ignores unknown tables, and a trigger is plain SQL.
final class LibraryExtraTablesCharacterizationTests: XCTestCase {
    private var directory: URL!

    override func setUpWithError() throws {
        directory = FileManager.default.temporaryDirectory.appendingPathComponent("LibraryExtraTables-\(UUID())")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: directory)
    }

    private func row(_ title: String, at seconds: TimeInterval, transcript: String?) -> Recording {
        Recording(
            id: UUID(), createdAt: Date(timeIntervalSince1970: seconds), type: .voice, audioFileName: "\(title).m4a",
            durationSeconds: 3, fileSizeBytes: 10, status: transcript == nil ? .unprocessed : .transcribed,
            transcriptionText: transcript, sourceDevice: nil, title: title
        )
    }

    func test_oldReaderOpensLibraryWithExtraTables() throws {
        let url = directory.appendingPathComponent(LibraryDatabase.fileName)
        var rows = [row("b", at: 20, transcript: "two words"), row("a", at: 10, transcript: nil)]
        do {
            let writer = LibraryDatabase(url: url)
            try writer.sync(rows)
            writer.close()
        }
        // Another build adds its own table and a trigger on our table.
        try sqlite(url, """
            CREATE TABLE IF NOT EXISTS unknown_side (id TEXT PRIMARY KEY NOT NULL);
            CREATE TRIGGER IF NOT EXISTS unknown_side_mark AFTER INSERT ON transcripts
                BEGIN INSERT OR IGNORE INTO unknown_side(id) VALUES (NEW.recording_id); END;
            """)

        let read = try XCTUnwrap(LibraryDatabase.readLibrary(in: directory))
        XCTAssertEqual(read.recordings, rows)
        XCTAssertEqual(read.skipped, 0)
        XCTAssertEqual(try LibraryDatabase.readCompleteRecordings(in: directory), rows)

        // A fresh writer (an older build after a restart) still writes a changed row; the trigger runs.
        let writer = LibraryDatabase(url: url)
        _ = try writer.load()
        rows[1].transcriptionText = "now transcribed"
        rows[0].title = "renamed"
        try writer.sync(rows)
        XCTAssertEqual(writer.lastSyncStats, .init(rowWrites: 1, transcriptWrites: 1, deletes: 0))
        writer.close()
        XCTAssertEqual(try LibraryDatabase.readCompleteRecordings(in: directory), rows)
    }
}
