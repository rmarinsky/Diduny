@testable import Diduny
import XCTest

@MainActor
final class OtherBuildLibraryTests: XCTestCase {
    private var root: URL!

    override func setUp() async throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent("OtherBuildLibraryTests-\(UUID().uuidString)")
    }

    override func tearDown() async throws {
        try? FileManager.default.removeItem(at: root)
    }

    private func snapshot(_ dir: URL) -> [String: Data] {
        let paths = FileManager.default.enumerator(atPath: dir.path)?.allObjects as? [String] ?? []
        // `-shm` is SQLite's shared-memory index: every reader takes its read locks in it. Not data.
        return Dictionary(uniqueKeysWithValues: paths.filter { !$0.hasSuffix("-shm") }.compactMap { path in
            (try? Data(contentsOf: dir.appendingPathComponent(path))).map { (path, $0) }
        })
    }

    private func waitForOtherBuildRows(_ store: RecordingsLibraryStorage, count: Int) async throws {
        for _ in 0 ..< 200 where store.otherBuildRecordings.count != count {
            try await Task.sleep(nanoseconds: 10_000_000)
        }
        XCTAssertEqual(store.otherBuildRecordings.count, count)
    }

    func test_otherBuildRows_areListedPlayableAndNeverChanged() async throws {
        let prodDir = root.appendingPathComponent("prod")
        let prod = RecordingsLibraryStorage(baseDirectory: prodDir, audioCompressor: { $0 })
        let prodID = try XCTUnwrap(prod.saveRecording(audioData: Data([1, 2, 3]), type: .meeting, duration: 60,
                                                      transcriptionText: "prod meeting",
                                                      createdAt: Date(timeIntervalSince1970: 0), forceSave: true))
        let before = snapshot(prodDir)

        let dev = RecordingsLibraryStorage(baseDirectory: root.appendingPathComponent("dev"),
                                           audioCompressor: { $0 }, otherBuildDirectory: prodDir)
        let devID = try XCTUnwrap(dev.saveRecording(audioData: Data([4]), type: .voice, duration: 1, forceSave: true))
        try await waitForOtherBuildRows(dev, count: 1)

        // Mixed into one list, newest first; own rows stay editable.
        XCTAssertEqual(dev.libraryRecordings.map(\.id), [devID, prodID])
        XCTAssertTrue(dev.isOtherBuildRecording(prodID))
        XCTAssertFalse(dev.isOtherBuildRecording(devID))
        let prodRow = try XCTUnwrap(dev.libraryRecordings.first { $0.id == prodID })
        XCTAssertTrue(dev.audioFileURL(for: prodRow).path.hasPrefix(prodDir.path))
        XCTAssertTrue(dev.hasPlayableAudio(for: prodRow))

        // Deleting and retention from DEV do not reach production.
        _ = dev.deleteRecordings([prodID])
        dev.pruneExpiredRecordings(now: .distantFuture)
        dev.reloadOtherBuildLibrary()
        try await waitForOtherBuildRows(dev, count: 1)
        XCTAssertEqual(snapshot(prodDir), before)
    }

    func test_reader_skipsRowsItCannotDecode() throws {
        let dir = root.appendingPathComponent("prod")
        let prod = RecordingsLibraryStorage(baseDirectory: dir, audioCompressor: { $0 })
        let id = try XCTUnwrap(prod.saveRecording(audioData: Data([1]), type: .voice, duration: 1, forceSave: true))
        _ = try XCTUnwrap(prod.saveRecording(audioData: Data([2]), type: .voice, duration: 1, forceSave: true))
        let row = try XCTUnwrap(prod.recordings.first { $0.id == id })
        prod.flushPendingWrites()
        // A row a newer build wrote: its type is unknown here.
        let meta = String(decoding: try JSONEncoder.iso8601.encode(row), as: UTF8.self)
            .replacingOccurrences(of: "\"voice\"", with: "\"typeFromANewerBuild\"")
        try sqlite(dir.appendingPathComponent(LibraryDatabase.fileName),
                   "UPDATE recordings SET meta = CAST('\(meta)' AS BLOB) WHERE id = '\(id.uuidString)'")

        XCTAssertEqual(RecordingsLibraryStorage.readOtherBuildRecordings(in: dir).count, 1)
    }

    func test_reader_readsTheJSONOfABuildBeforeSQLite() throws {
        let dir = root.appendingPathComponent("old")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let row = Recording(id: UUID(), createdAt: Date(timeIntervalSince1970: 0), type: .meeting, audioFileName: "a.flac",
                            durationSeconds: 1, fileSizeBytes: 1, status: .transcribed, sourceDevice: nil)
        var rows = try XCTUnwrap(JSONSerialization.jsonObject(with: JSONEncoder.iso8601.encode([row])) as? [[String: Any]])
        var future = rows[0]
        future["type"] = "typeFromANewerBuild"
        rows.append(future)
        try JSONSerialization.data(withJSONObject: rows).write(to: dir.appendingPathComponent(LibraryDatabase.legacyFileName))

        XCTAssertEqual(RecordingsLibraryStorage.readOtherBuildRecordings(in: dir).map(\.id), [row.id])
        XCTAssertFalse(FileManager.default.fileExists(atPath: dir.appendingPathComponent(LibraryDatabase.fileName).path))
    }
}
