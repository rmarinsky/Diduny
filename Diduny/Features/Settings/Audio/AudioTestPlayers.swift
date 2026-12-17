import AVFoundation
import Foundation

/// Plays back a test clip from Settings > Audio and reports when it ends.
@Observable
@MainActor
final class AudioTestPlayback: NSObject, AVAudioPlayerDelegate {
    private(set) var isPlaying = false
    private var player: AVAudioPlayer?
    var onFinish: (() -> Void)?

    func play(_ url: URL) throws {
        let player = try AVAudioPlayer(contentsOf: url)
        player.delegate = self
        player.play()
        self.player = player
        isPlaying = true
    }

    func stop() {
        player?.stop()
        player = nil
        isPlaying = false
    }

    nonisolated func audioPlayerDidFinishPlaying(_: AVAudioPlayer, successfully _: Bool) {
        Task { @MainActor in
            self.player = nil
            self.isPlaying = false
            self.onFinish?()
        }
    }
}

/// "Test system audio": capture a short clip of what the Mac plays, then play it back.
/// The meeting audio test flow (moved here from the removed `MeetingAudioSettingsView`).
@Observable
@MainActor
final class SystemAudioTester {
    private(set) var isCapturing = false
    private(set) var clipURL: URL?
    private(set) var status = ""
    /// Level (0...1) of the captured system audio while a capture runs; 0 otherwise.
    private(set) var level: Float = 0
    let playback = AudioTestPlayback()
    private var service: SystemAudioCaptureService?

    init() {
        playback.onFinish = { [weak self] in self?.status = String(localized: "Playback finished") }
    }

    func toggleCapture() async {
        if isCapturing { await stop() } else { await start() }
    }

    func togglePlayback() {
        if playback.isPlaying {
            playback.stop()
            status = ""
            return
        }
        guard let clipURL else { status = String(localized: "No capture available"); return }
        do {
            try playback.play(clipURL)
            status = String(localized: "Playing captured audio...")
        } catch {
            status = String(localized: "Playback error: \(error.localizedDescription)")
        }
    }

    func cleanUp() {
        if isCapturing, let service { Task { _ = try? await service.stopCapture() } }
        isCapturing = false
        level = 0
        playback.stop()
        service = nil
        if let clipURL { try? FileManager.default.removeItem(at: clipURL) }
        clipURL = nil
    }

    private func start() async {
        #if DEBUG
            // Fake system audio (test-plan 2.2): a silent clip, no Screen Recording permission.
            if UITestHarness.usesFakeAudio {
                let url = FileManager.default.temporaryDirectory.appendingPathComponent("test_system_audio_\(UUID().uuidString).wav")
                try? UITestHarness.silentWAV().write(to: url)
                clipURL = url
                isCapturing = true
                status = String(localized: "Capturing... Play some audio on your Mac, then press Stop.")
                return
            }
        #endif
        guard await SystemAudioCaptureService.checkPermission() else {
            status = String(localized: "Screen Recording permission required. Please enable in System Settings > Privacy & Security.")
            return
        }
        if let clipURL { try? FileManager.default.removeItem(at: clipURL) }
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("test_system_audio_\(UUID().uuidString).wav")
        clipURL = url
        let service = SystemAudioCaptureService()
        service.onError = { [weak self] error in
            DispatchQueue.main.async {
                self?.status = String(localized: "Error: \(error.localizedDescription)")
                self?.isCapturing = false
            }
        }
        service.onSystemLevel = { [weak self] level in
            DispatchQueue.main.async { if self?.isCapturing == true { self?.level = level } }
        }
        self.service = service
        do {
            try await service.startCapture(to: url)
            isCapturing = true
            status = String(localized: "Capturing... Play some audio on your Mac, then press Stop.")
        } catch {
            status = String(localized: "Error starting capture: \(error.localizedDescription)")
        }
    }

    private func stop() async {
        do {
            _ = try await service?.stopCapture()
            status = String(localized: "Capture saved. Press Play to listen.")
        } catch {
            status = String(localized: "Error stopping capture: \(error.localizedDescription)")
        }
        isCapturing = false
        level = 0
    }
}

/// What the microphone test needs from a recorder (a fake in tests).
@MainActor
protocol MicTestRecording: AnyObject {
    var isRecording: Bool { get }
    func startRecording(device: AudioDevice?) async throws
    func stopRecording() async throws -> Data
    func cancelRecording()
}

extension AudioRecorderService: MicTestRecording {}

/// Meetings page "Microphone level" test (SET-3): one stored task from Test to the saved clip, so a page closed
/// during the start turns the microphone off, a second click does not start twice, and a test stops by itself
/// after 30 seconds, saved as if Stop was pressed.
@MainActor
@Observable
final class MicTestController {
    static let defaultLimit: Duration = .seconds(30)

    /// Created on the first Test, so opening the page builds no recorder.
    private(set) var recorder: (any MicTestRecording)?
    /// True from Test until the clip is saved or the test ends: the button reads Stop for the whole time.
    private(set) var isTesting = false
    private(set) var clipURL: URL?
    var status = ""

    @ObservationIgnored private let makeRecorder: @MainActor () -> any MicTestRecording
    @ObservationIgnored private let limit: Duration
    @ObservationIgnored private let folder: URL
    @ObservationIgnored private var task: Task<Void, Never>?
    @ObservationIgnored private var stopRequested = false

    init(
        limit: Duration = MicTestController.defaultLimit,
        folder: URL = FileManager.default.temporaryDirectory,
        makeRecorder: @escaping @MainActor () -> any MicTestRecording = { AudioRecorderService() }
    ) {
        self.limit = limit
        self.folder = folder
        self.makeRecorder = makeRecorder
    }

    func start(device: AudioDevice?) {
        guard task == nil else { return }
        let recorder = recorder ?? makeRecorder()
        self.recorder = recorder
        stopRequested = false
        isTesting = true
        status = String(localized: "Recording... speak into your microphone")
        task = Task { [weak self] in
            await self?.run(recorder, device: device)
        }
    }

    /// Stop: saves the clip, also when pressed while the microphone is still starting.
    func stop() {
        guard let task else { return }
        stopRequested = true
        task.cancel()
    }

    /// The page closed: microphone off, no clip kept.
    func cleanUp() {
        stopRequested = false
        task?.cancel()
        recorder?.cancelRecording()
        if let clipURL { try? FileManager.default.removeItem(at: clipURL) }
        clipURL = nil
    }

    /// Waits for the running test to end (tests).
    func waitUntilIdle() async {
        await task?.value
    }

    private func run(_ recorder: any MicTestRecording, device: AudioDevice?) async {
        defer {
            task = nil
            isTesting = false
        }
        do {
            try await recorder.startRecording(device: device)
            try Task.checkCancellation()
            try await Task.sleep(for: limit)
            try await save(recorder)
        } catch is CancellationError {
            if stopRequested, recorder.isRecording {
                do { try await save(recorder) } catch { status = String(localized: "Error: \(error.localizedDescription)") }
            } else {
                recorder.cancelRecording()
                status = ""
            }
        } catch {
            status = String(localized: "Error: \(error.localizedDescription)")
        }
    }

    private func save(_ recorder: any MicTestRecording) async throws {
        let data = try await recorder.stopRecording()
        // The page closed while the recorder stopped: keep no clip.
        if Task.isCancelled, !stopRequested { return }
        let url = folder.appendingPathComponent("test_recording_\(UUID().uuidString).wav")
        try data.write(to: url, options: .atomic)
        if let clipURL { try? FileManager.default.removeItem(at: clipURL) }
        clipURL = url
        status = String(localized: "Recording saved. Press Play to listen.")
    }
}
