@testable import Diduny
import XCTest

/// SET-1 (h): the profile is read from disk once; save and delete keep the memory copy right.
final class VoiceProfileStoreTests: XCTestCase {
    private func folder() throws -> URL {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("VoiceProfile-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }

    func testSecondLoadReadsNoFile() throws {
        let dir = try folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let store = VoiceProfileStore(directory: dir)
        let before = VoiceProfileStore.fileReads
        XCTAssertNil(store.load())
        XCTAssertNil(store.load())
        XCTAssertEqual(VoiceProfileStore.fileReads - before, 1)
    }

    func testSaveThenLoadAndDeleteThenLoad() throws {
        let dir = try folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let store = VoiceProfileStore(directory: dir)
        XCTAssertNil(store.load())
        let date = Date(timeIntervalSince1970: 1_800_000_000)
        try store.save(embedding: [0.1, 0.2], at: date)
        XCTAssertEqual(store.load(), VoiceProfileStore.Profile(embedding: [0.1, 0.2], savedAt: date))
        XCTAssertEqual(VoiceProfileStore(directory: dir).load()?.embedding, [0.1, 0.2], "another value of the store sees it")
        try store.delete()
        XCTAssertNil(store.load())
        XCTAssertFalse(FileManager.default.fileExists(atPath: store.fileURL.path))
    }
}
