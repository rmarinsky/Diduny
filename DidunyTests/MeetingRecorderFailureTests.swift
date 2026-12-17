import AVFoundation
@testable import Diduny
import XCTest

/// MEET-4: a meeting whose capture fails to start or stop leaves the recorder ready for the next one.
final class MeetingRecorderFailureTests: XCTestCase {
    private struct StartFailed: Error {}
    private struct StopFailed: Error {}

    private final class FakeCapture: SystemAudioCapturing {
        var captureMicrophone = false
        var microphoneDevice: AudioDevice?
        var micGain: Float = 1
        var systemGain: Float = 1
        var chunkDurationSeconds: TimeInterval = 300
        var chunkURLProvider: ((Int) -> URL)?
        var onChunkRotated: ((Int, URL, Date, Int64, Double) -> Void)?
        var tracksURL: URL?
        var onError: ((Error) -> Void)?
        var onCaptureStarted: (() -> Void)?
        var onRawAudioData: ((Data) -> Void)?
        var onMixedSamples: (([Float]) -> Void)?
        var onMicrophoneSilent: (() -> Void)?
        var onSystemAudioSilent: (() -> Void)?
        var onStatusMessage: ((String) -> Void)?
        var writtenFrames = 0

        var failStart = false
        var failStop = false
        /// Frames written to the chunk before the start fails or succeeds.
        var framesAtStart = 0
        private(set) var stopCalls = 0
        private var url: URL?

        func startCapture(to outputURL: URL) async throws {
            url = outputURL
            try MeetingRecorderFailureTests.writeWAV(outputURL, frames: framesAtStart)
            writtenFrames = framesAtStart
            if failStart { throw StartFailed() }
        }

        func stopCapture() async throws -> URL? {
            stopCalls += 1
            if failStop { throw StopFailed() }
            return url
        }

        func synchronousFlushForSleep() -> URL? { url }
    }

    private var base: URL!

    override func setUpWithError() throws {
        base = FileManager.default.temporaryDirectory.appendingPathComponent("meet4-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: base, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: base)
    }

    /// A 16 kHz mono 16-bit WAV with `frames` frames (0 = header only).
    static func writeWAV(_ url: URL, frames: Int) throws {
        let settings: [String: Any] = [
            AVFormatIDKey: kAudioFormatLinearPCM, AVSampleRateKey: 16000.0, AVNumberOfChannelsKey: 1,
            AVLinearPCMBitDepthKey: 16, AVLinearPCMIsFloatKey: false, AVLinearPCMIsBigEndianKey: false,
        ]
        let file = try AVAudioFile(forWriting: url, settings: settings)
        guard frames > 0 else { return }
        let buffer = try XCTUnwrap(AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: AVAudioFrameCount(frames)))
        buffer.frameLength = AVAudioFrameCount(frames)
        try file.write(from: buffer)
    }

    private func makeRecorder(_ capture: FakeCapture, store: InProgressRecordingStore, removes: Bool = true) -> MeetingRecorderService {
        let recorder = MeetingRecorderService()
        recorder.makeCapture = { capture }
        recorder.makeStore = { store }
        recorder.removesEmptyFolderAfterFailedStart = removes
        return recorder
    }

    private func folders(_ store: InProgressRecordingStore) async throws -> [UUID] {
        try await store.allInProgressRecordingIDs()
    }

    func testFailedStartWithNoFramesRemovesFolderAndResetsState() async throws {
        let store = try InProgressRecordingStore(baseDirectory: base)
        let failing = FakeCapture()
        failing.failStart = true
        let recorder = makeRecorder(failing, store: store)

        do {
            try await recorder.startRecording()
            XCTFail("the start should fail")
        } catch is StartFailed {}

        XCTAssertNil(recorder.currentRecordingId)
        XCTAssertFalse(recorder.isRecording)
        let afterFailure = try await folders(store)
        XCTAssertEqual(afterFailure, [])

        let working = FakeCapture()
        working.framesAtStart = 1600
        recorder.makeCapture = { working }
        try await recorder.startRecording()
        XCTAssertTrue(recorder.isRecording)
        _ = try await recorder.stopRecording()
    }

    func testFailedStartKeepsTheFolderWhileTheOwnerDecisionIsOff() async throws {
        XCTAssertFalse(MeetingRecorderService.removesEmptyFolderAfterFailedStartByDefault)
        let store = try InProgressRecordingStore(baseDirectory: base)
        let failing = FakeCapture()
        failing.failStart = true
        let recorder = makeRecorder(failing, store: store, removes: false)

        do { try await recorder.startRecording() } catch is StartFailed {}

        XCTAssertNil(recorder.currentRecordingId)
        XCTAssertFalse(recorder.isRecording)
        let kept = try await folders(store)
        XCTAssertEqual(kept.count, 1)
    }

    func testFailedStartWithFramesKeepsFolder() async throws {
        let store = try InProgressRecordingStore(baseDirectory: base)
        let failing = FakeCapture()
        failing.failStart = true
        failing.framesAtStart = 16000
        let recorder = makeRecorder(failing, store: store)

        do { try await recorder.startRecording() } catch is StartFailed {}

        let kept = try await folders(store)
        XCTAssertEqual(kept.count, 1)
        XCTAssertFalse(recorder.isRecording)
    }

    func testHeaderOnlyChunkCountsAsEmpty() throws {
        let empty = base.appendingPathComponent("empty", isDirectory: true)
        try FileManager.default.createDirectory(at: empty, withIntermediateDirectories: true)
        try Self.writeWAV(empty.appendingPathComponent("chunk_001.wav"), frames: 0)
        XCTAssertTrue(MeetingRecorderService.chunksHoldNoAudio(in: empty))

        let tiny = base.appendingPathComponent("tiny", isDirectory: true)
        try FileManager.default.createDirectory(at: tiny, withIntermediateDirectories: true)
        try Data(count: 44).write(to: tiny.appendingPathComponent("chunk_001.wav"))
        XCTAssertTrue(MeetingRecorderService.chunksHoldNoAudio(in: tiny))

        let full = base.appendingPathComponent("full", isDirectory: true)
        try FileManager.default.createDirectory(at: full, withIntermediateDirectories: true)
        try Self.writeWAV(full.appendingPathComponent("chunk_001.wav"), frames: 0)
        try Self.writeWAV(full.appendingPathComponent("chunk_002.wav"), frames: 1)
        XCTAssertFalse(MeetingRecorderService.chunksHoldNoAudio(in: full))

        let broken = base.appendingPathComponent("broken", isDirectory: true)
        try FileManager.default.createDirectory(at: broken, withIntermediateDirectories: true)
        try Data(repeating: 7, count: 400).write(to: broken.appendingPathComponent("chunk_001.wav"))
        XCTAssertFalse(MeetingRecorderService.chunksHoldNoAudio(in: broken))
    }

    func testStopErrorStillStopsAndAllowsNextStart() async throws {
        let store = try InProgressRecordingStore(baseDirectory: base)
        let capture = FakeCapture()
        capture.framesAtStart = 1600
        capture.failStop = true
        let recorder = makeRecorder(capture, store: store)

        try await recorder.startRecording()
        let url = try await recorder.stopRecording()
        XCTAssertNotNil(url)
        XCTAssertFalse(recorder.isRecording)
        XCTAssertEqual(capture.stopCalls, 1)

        let next = FakeCapture()
        next.framesAtStart = 1600
        recorder.makeCapture = { next }
        try await recorder.startRecording()
        XCTAssertTrue(recorder.isRecording)
        _ = try await recorder.stopRecording()
    }
}
