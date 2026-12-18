@testable import Diduny
import Foundation
import Testing

/// MOD-3c: the YouTube temp sweep (off by default, waiting for the owner).
struct RemoteMediaTempSweeperTests {
    private let root: URL = {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("sweep-\(UUID().uuidString)", isDirectory: true)
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }()

    private func folder(_ name: String, age: TimeInterval, now: Date) throws -> URL {
        let url = root.appendingPathComponent(name, isDirectory: true)
        try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        let file = url.appendingPathComponent("audio.m4a")
        try Data(count: 1000).write(to: file)
        let date = now.addingTimeInterval(-age)
        try FileManager.default.setAttributes([.modificationDate: date], ofItemAtPath: file.path)
        try FileManager.default.setAttributes([.modificationDate: date], ofItemAtPath: url.path)
        return url
    }

    @Test func offByDefault() {
        #expect(RemoteMediaTempSweeper.isEnabled == false)
    }

    @Test func removesOnlyOldUnreferencedDownloadFolders() throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let now = Date()
        let old = try folder("diduny-youtube-audio-old", age: 2 * 86400, now: now)
        let referenced = try folder("diduny-youtube-audio-kept", age: 2 * 86400, now: now)
        let fresh = try folder("diduny-youtube-audio-fresh", age: 3600, now: now)
        let other = try folder("diduny-extractor-x", age: 2 * 86400, now: now)
        let file = root.appendingPathComponent("diduny-youtube-audio-file")
        try Data(count: 10).write(to: file)
        try FileManager.default.setAttributes([.modificationDate: now.addingTimeInterval(-2 * 86400)], ofItemAtPath: file.path)

        let result = RemoteMediaTempSweeper.sweep(
            temporaryDirectory: root,
            referencedPaths: [referenced.standardizedFileURL.path],
            now: now
        )

        #expect(result.removed == 1)
        #expect(result.bytes == 1000)
        #expect(!FileManager.default.fileExists(atPath: old.path))
        #expect(FileManager.default.fileExists(atPath: referenced.path))
        #expect(FileManager.default.fileExists(atPath: fresh.path))
        #expect(FileManager.default.fileExists(atPath: other.path))
        #expect(FileManager.default.fileExists(atPath: file.path))
    }

    @Test func aFreshFileKeepsAnOldFolder() throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let now = Date()
        let url = try folder("diduny-youtube-audio-active", age: 2 * 86400, now: now)
        try Data(count: 5).write(to: url.appendingPathComponent("part.m4a")) // written now
        let result = RemoteMediaTempSweeper.sweep(temporaryDirectory: root, referencedPaths: [], now: now)
        #expect(result.removed == 0)
        #expect(FileManager.default.fileExists(atPath: url.path))
    }
}
