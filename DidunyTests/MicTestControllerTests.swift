@testable import Diduny
import Foundation
import Testing

/// SET-3: the Meetings page microphone test with a fake recorder.
@MainActor
struct MicTestControllerTests {
    @MainActor
    final class FakeRecorder: MicTestRecording {
        private(set) var isRecording = false
        private(set) var starts = 0
        private(set) var cancels = 0
        private(set) var stops = 0
        /// When set, `startRecording` waits until `finishStart()`.
        var holdStart = false
        private var startWaiter: CheckedContinuation<Void, Never>?

        func startRecording(device _: AudioDevice?) async throws {
            starts += 1
            if holdStart {
                await withCheckedContinuation { startWaiter = $0 }
            }
            isRecording = true
        }

        func finishStart() {
            startWaiter?.resume()
            startWaiter = nil
        }

        var isWaitingInStart: Bool { startWaiter != nil }

        func stopRecording() async throws -> Data {
            stops += 1
            isRecording = false
            return Data("RIFF".utf8)
        }

        func cancelRecording() {
            cancels += 1
            isRecording = false
        }
    }

    private let folder: URL = {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("mic-test-\(UUID().uuidString)")
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }()

    private func makeController(_ fake: FakeRecorder, limit: Duration = .seconds(30)) -> MicTestController {
        MicTestController(limit: limit, folder: folder, makeRecorder: { fake })
    }

    private func waitUntil(_ condition: () -> Bool) async {
        for _ in 0 ..< 500 where !condition() {
            try? await Task.sleep(for: .milliseconds(5))
        }
    }

    @Test func leaveDuringStartTurnsMicOff() async {
        let fake = FakeRecorder()
        fake.holdStart = true
        let controller = makeController(fake)
        controller.start(device: nil)
        await waitUntil { fake.isWaitingInStart }
        controller.cleanUp() // the page closed while the microphone was starting
        fake.finishStart()
        await controller.waitUntilIdle()
        #expect(fake.isRecording == false)
        #expect(fake.cancels >= 1)
        #expect(controller.clipURL == nil)
        #expect(controller.isTesting == false)
    }

    @Test func doubleClickStartsOnce() async {
        let fake = FakeRecorder()
        fake.holdStart = true
        let controller = makeController(fake)
        controller.start(device: nil)
        controller.start(device: nil)
        await waitUntil { fake.isWaitingInStart }
        #expect(fake.starts == 1)
        #expect(controller.isTesting) // the button reads Stop during the start
        controller.cleanUp()
        fake.finishStart()
        await controller.waitUntilIdle()
    }

    @Test func limitReachedSavesClip() async throws {
        let fake = FakeRecorder()
        let controller = makeController(fake, limit: .milliseconds(100))
        controller.start(device: nil)
        await controller.waitUntilIdle()
        let url = try #require(controller.clipURL)
        #expect(FileManager.default.fileExists(atPath: url.path))
        #expect(controller.status == String(localized: "Recording saved. Press Play to listen."))
        #expect(fake.stops == 1)
        #expect(controller.isTesting == false)
        controller.cleanUp()
        #expect(!FileManager.default.fileExists(atPath: url.path))
    }

    @Test func stopSavesClip() async throws {
        let fake = FakeRecorder()
        let controller = makeController(fake)
        controller.start(device: nil)
        await waitUntil { fake.isRecording }
        controller.stop()
        await controller.waitUntilIdle()
        let url = try #require(controller.clipURL)
        #expect(FileManager.default.fileExists(atPath: url.path))
        #expect(fake.stops == 1)
        #expect(fake.cancels == 0)
        #expect(controller.status == String(localized: "Recording saved. Press Play to listen."))
        controller.cleanUp()
    }

    @Test func stopDuringStartStillSavesClip() async throws {
        let fake = FakeRecorder()
        fake.holdStart = true
        let controller = makeController(fake)
        controller.start(device: nil)
        await waitUntil { fake.isWaitingInStart }
        controller.stop()
        fake.finishStart()
        await controller.waitUntilIdle()
        #expect(controller.clipURL != nil)
        #expect(fake.isRecording == false)
        controller.cleanUp()
    }

    @Test func secondTestReplacesTheClip() async throws {
        let fake = FakeRecorder()
        let controller = makeController(fake, limit: .milliseconds(20))
        controller.start(device: nil)
        await controller.waitUntilIdle()
        let first = try #require(controller.clipURL)
        controller.start(device: nil)
        await controller.waitUntilIdle()
        let second = try #require(controller.clipURL)
        #expect(first != second)
        #expect(!FileManager.default.fileExists(atPath: first.path))
        controller.cleanUp()
    }

    @Test func noRecorderUntilTheFirstTest() {
        let controller = MicTestController(makeRecorder: { Issue.record("recorder built on open"); return FakeRecorder() })
        #expect(controller.recorder == nil)
        #expect(controller.isTesting == false)
    }
}
