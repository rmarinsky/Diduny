import AVFoundation
import Foundation
import os
import ScreenCaptureKit

final class MeetingRecorderService: NSObject {
    // MARK: - Properties

    private var systemAudioService: SystemAudioCapturing?
    /// Seams for tests (MEET-4).
    var makeCapture: () -> SystemAudioCapturing = { SystemAudioCaptureService() }
    var makeStore: () throws -> InProgressRecordingStore = { try InProgressRecordingStore.sharedStore() }
    /// D-4, waiting for the owner: when on, the in-progress folder of a meeting that failed to start is removed
    /// if it holds no audio frame (otherwise the next launch shows it as a "needs recovery" row). Off: kept, as before.
    static let removesEmptyFolderAfterFailedStartByDefault = false
    var removesEmptyFolderAfterFailedStart = MeetingRecorderService.removesEmptyFolderAfterFailedStartByDefault
    private var outputURL: URL?
    private var startTime: Date?
    /// UUID of the active in-progress recording directory (nil when not recording).
    private(set) var currentRecordingId: UUID?
    /// Per-recording in-progress directory under Application Support. Owned by the store.
    private var inProgressDirectoryURL: URL?
    /// Ordered list of chunk URLs for the active recording (closed + currently writing).
    /// Used at stop time to drive `MeetingChunkStitcher`.
    private var chunkURLs: [URL] = []
    /// Chunk-rotation interval forwarded to `SystemAudioCaptureService`. Tests override; production uses default.
    var chunkDurationSeconds: TimeInterval = 300

    private(set) var isRecording = false

    var currentRecordingPath: String? {
        outputURL?.path
    }

    var audioSource: MeetingAudioSource = .systemOnly
    var microphoneDevice: AudioDevice?
    var onError: ((Error) -> Void)?
    var onRecordingStarted: (() -> Void)?
    var onRecordingStopped: ((URL?) -> Void)?
    var onRealtimeAudioData: ((Data) -> Void)? {
        didSet {
            systemAudioService?.onRawAudioData = onRealtimeAudioData
        }
    }

    /// What the last stopped recording holds: Translate meeting's offsets depend on it (ADR-0013 D4).
    private(set) var lastRecordingStats = (totalFrames: 0, skippedChunks: 0)

    /// Frames the saved audio holds so far; 0 before capture starts.
    var writtenFrames: Int { systemAudioService?.writtenFrames ?? 0 }

    var onMixedSamples: (([Float]) -> Void)? {
        didSet {
            systemAudioService?.onMixedSamples = onMixedSamples
        }
    }

    var onMicrophoneSilent: (() -> Void)?
    var onSystemAudioSilent: (() -> Void)?
    var onStatusMessage: ((String) -> Void)?

    var recordingDuration: TimeInterval {
        guard let start = startTime else { return 0 }
        return Date().timeIntervalSince(start)
    }

    // MARK: - Permission Check

    static func checkPermission() async -> Bool {
        await SystemAudioCaptureService.checkPermission()
    }

    // MARK: - Start Recording

    func startRecording() async throws {
        guard !isRecording else {
            Log.recording.warning("Already recording")
            return
        }

        Log.recording.info("Starting meeting recording, source: \(self.audioSource.displayName)")

        // Allocate a stable per-recording directory under Application Support.
        // This replaces the old temporaryDirectory approach (RLR-M1).
        let recordingId = UUID()
        let directoryURL: URL
        let firstChunkURL: URL
        do {
            let store = try makeStore()
            directoryURL = try await store.directoryURL(for: recordingId)
            firstChunkURL = directoryURL.appendingPathComponent(Self.chunkFilename(forIndex: 1))
        } catch {
            Log.recording.error("Failed to create in-progress recording directory: \(error)")
            throw MeetingRecorderError.fileCreationFailed
        }
        currentRecordingId = recordingId
        inProgressDirectoryURL = directoryURL
        chunkURLs = [firstChunkURL]
        outputURL = firstChunkURL

        guard let outputURL else {
            throw MeetingRecorderError.fileCreationFailed
        }

        // Determine whether to capture microphone
        var enableMic = false
        if audioSource == .systemPlusMicrophone {
            let micPermission = AVCaptureDevice.authorizationStatus(for: .audio)
            if micPermission == .notDetermined {
                let granted = await AVCaptureDevice.requestAccess(for: .audio)
                enableMic = granted
                if !granted {
                    Log.recording.warning("Microphone permission denied, falling back to system-only")
                }
            } else if micPermission == .authorized {
                enableMic = true
            } else {
                Log.recording.warning("Microphone permission not authorized, falling back to system-only")
            }
        }

        let service = makeCapture()
        service.captureMicrophone = enableMic
        service.microphoneDevice = enableMic ? microphoneDevice : nil
        service.micGain = SettingsStorage.shared.meetingMicGain
        service.systemGain = SettingsStorage.shared.meetingSystemGain
        service.onRawAudioData = onRealtimeAudioData
        service.onMixedSamples = onMixedSamples
        service.onStatusMessage = { [weak self] message in
            self?.onStatusMessage?(message)
        }

        service.tracksURL = directoryURL.appendingPathComponent(Self.tracksFilename)

        // Chunk rotation wiring (RLR-M3b).
        service.chunkDurationSeconds = chunkDurationSeconds
        service.chunkURLProvider = { [directoryURL] index in
            directoryURL.appendingPathComponent(Self.chunkFilename(forIndex: index))
        }
        service.onChunkRotated = { [weak self] closedIndex, closedURL, closedAt, byteCount, durationSeconds in
            self?.handleChunkRotated(
                closedIndex: closedIndex,
                closedURL: closedURL,
                closedAt: closedAt,
                byteCount: byteCount,
                durationSeconds: durationSeconds,
                directoryURL: directoryURL
            )
        }

        service.onError = { [weak self] error in
            Log.recording.error("Audio capture error: \(error.localizedDescription)")
            self?.onError?(error)
        }

        service.onCaptureStarted = {
            Log.recording.info("Audio capture started successfully")
        }

        service.onMicrophoneSilent = { [weak self] in
            Log.recording.info("Microphone is silent (informational)")
            self?.onMicrophoneSilent?()
        }

        service.onSystemAudioSilent = { [weak self] in
            Log.recording.info("System audio is silent (informational)")
            self?.onSystemAudioSilent?()
        }

        systemAudioService = service

        do {
            try await service.startCapture(to: outputURL)
        } catch {
            // MEET-4: a failed start leaves the recorder ready for the next meeting.
            let frames = service.writtenFrames
            systemAudioService = nil
            currentRecordingId = nil
            inProgressDirectoryURL = nil
            chunkURLs = []
            self.outputURL = nil
            if removesEmptyFolderAfterFailedStart, frames == 0, Self.chunksHoldNoAudio(in: directoryURL) {
                try? await makeStore().cleanup(recordingId: recordingId)
                Log.recording.notice("Removed the empty in-progress folder of a meeting that did not start \(recordingId, privacy: .public)")
            }
            throw error
        }

        isRecording = true
        startTime = Date()

        // Write initial manifest so recovery can find this session immediately.
        // Chunks are 16 kHz mono 16-bit regardless of capture mode (mic+system are mixed to mono).
        let initialManifest = InProgressRecordingManifest(
            id: recordingId,
            schemaVersion: 1,
            type: .meeting,
            startedAt: startTime!,
            sourceDevice: nil,
            audioConfig: InProgressRecordingManifest.AudioConfig(
                sampleRate: 16000,
                channels: 1,
                bitDepth: 16
            ),
            chunks: [
                InProgressRecordingManifest.ChunkEntry(
                    index: 1,
                    filename: Self.chunkFilename(forIndex: 1),
                    byteCount: 0,
                    durationSeconds: 0,
                    closedAt: nil
                )
            ],
            lastWriteAt: startTime!,
            recordingInterruptedBySleep: false
        )
        if let store = try? makeStore() {
            try? await store.writeManifest(initialManifest, for: recordingId)
        }

        Log.recording.info("Recording started (captureMicrophone=\(service.captureMicrophone))")
        onRecordingStarted?()
    }

    // MARK: - Stop Recording

    func stopRecording() async throws -> URL? {
        guard isRecording else {
            Log.recording.warning("Not recording")
            return nil
        }

        Log.recording.info("Stopping meeting recording...")

        let capturedRecordingId = currentRecordingId
        let capturedChunkURLs = chunkURLs
        let capturedDirectoryURL = inProgressDirectoryURL
        do {
            _ = try await systemAudioService?.stopCapture()
        } catch {
            // MEET-4: the file on disk holds the audio up to the last buffer; finish the stop so the next
            // meeting can start.
            let nsError = error as NSError
            Log.recording.error("Capture stop failed: \(nsError.domain, privacy: .public) \(nsError.code, privacy: .public)")
        }
        lastRecordingStats = (systemAudioService?.writtenFrames ?? 0, 0)
        systemAudioService = nil
        onRealtimeAudioData = nil // Only now: capture has stopped (ADR-0013 D1).
        isRecording = false

        let stopTime = Date()
        let duration = startTime.map { stopTime.timeIntervalSince($0) } ?? 0
        startTime = nil
        currentRecordingId = nil
        inProgressDirectoryURL = nil
        chunkURLs = []

        Log.recording.info(
            "Recording stopped, duration: \(String(format: "%.2f", duration))s across \(capturedChunkURLs.count) chunks"
        )

        // Stitch all chunks into a single output WAV (RLR-M4). Sits alongside the in-progress
        // directory so the directory cleanup downstream removes it together. The stitched file
        // lives at <dir>/stitched.wav until the AppDelegate hands it off to the library.
        let stitchedURL: URL?
        let stitchResult: MeetingChunkStitcher.Result?
        if let dir = capturedDirectoryURL, !capturedChunkURLs.isEmpty {
            let target = dir.appendingPathComponent("stitched.wav")
            do {
                let result = try MeetingChunkStitcher.stitch(chunkURLs: capturedChunkURLs, outputURL: target)
                stitchResult = result
                lastRecordingStats.skippedChunks = result.skippedChunks.count
                stitchedURL = result.outputURL
                Log.recording.info(
                    "Stitch ok: appended=\(result.appendedChunkCount) skipped=\(result.skippedChunks) totalDur=\(String(format: "%.2f", result.totalDurationSeconds))s"
                )
            } catch {
                Log.recording.error("Stitch FAILED: \(error.localizedDescription) — falling back to last chunk only")
                stitchResult = nil
                lastRecordingStats.skippedChunks = max(capturedChunkURLs.count - 1, 1)
                stitchedURL = capturedChunkURLs.last
            }
        } else {
            stitchResult = nil
            stitchedURL = capturedChunkURLs.last
        }

        var stitchedSize: Int64 = 0
        if let url = stitchedURL,
           let attrs = try? FileManager.default.attributesOfItem(atPath: url.path),
           let size = attrs[.size] as? Int64
        {
            stitchedSize = size
            Log.recording.info("Stitched file size: \(String(format: "%.2f", Double(size) / 1_000_000.0)) MB")
        }
        _ = stitchedSize

        // Update manifest: mark the last (currently-writing) chunk as cleanly closed.
        // Earlier chunks already have closedAt set by handleChunkRotated; nothing to update there.
        if let recordingId = capturedRecordingId,
           let store = try? makeStore(),
           var manifest = try? await store.readManifest(for: recordingId),
           !manifest.chunks.isEmpty,
           let lastChunkURL = capturedChunkURLs.last
        {
            let lastIdx = manifest.chunks.count - 1
            var lastByteCount: Int64 = 0
            if let attrs = try? FileManager.default.attributesOfItem(atPath: lastChunkURL.path),
               let size = attrs[.size] as? Int64
            {
                lastByteCount = size
            }
            let lastDuration: Double
            if let stitch = stitchResult {
                // Subtract durations of preceding (closed) chunks from total.
                let priorDurations = manifest.chunks.prefix(manifest.chunks.count - 1)
                    .reduce(0.0) { $0 + $1.durationSeconds }
                lastDuration = max(0, stitch.totalDurationSeconds - priorDurations)
            } else {
                // Stitch unavailable (no rotation happened): the whole recording is in chunk_001.
                lastDuration = duration
            }
            manifest.chunks[lastIdx].closedAt = stopTime
            manifest.chunks[lastIdx].byteCount = lastByteCount
            manifest.chunks[lastIdx].durationSeconds = lastDuration
            manifest.lastWriteAt = stopTime
            try? await store.writeManifest(manifest, for: recordingId)
        }

        onRecordingStopped?(stitchedURL)
        return stitchedURL
    }

    /// True when every `chunk_*.wav` in the folder holds no audio frame: a header-only file (44 bytes or less)
    /// or one that opens with length 0. A chunk that cannot be opened counts as holding audio (it is kept).
    static func chunksHoldNoAudio(in directoryURL: URL, fileManager: FileManager = .default) -> Bool {
        guard let names = try? fileManager.contentsOfDirectory(atPath: directoryURL.path) else { return false }
        for name in names where name.hasPrefix("chunk_") && name.hasSuffix(".wav") {
            let url = directoryURL.appendingPathComponent(name)
            let size = (try? fileManager.attributesOfItem(atPath: url.path)[.size] as? Int64) ?? nil
            if let size, size <= 44 { continue }
            guard let file = try? AVAudioFile(forReading: url), file.length == 0 else { return false }
        }
        return true
    }

    // MARK: - Sleep Flush

    /// Synchronously flushes and closes the current audio file chunk for the
    /// `willSleepNotification` handler.
    ///
    /// Called on a power-management background thread (NOT MainActor / not async).
    /// The `AVAudioFile` close inside `SystemAudioCaptureService.synchronousFlushForSleep()`
    /// is already synchronous — no `DispatchSemaphore` is needed.
    ///
    /// After calling this, `isRecording` remains true at the service level until the caller
    /// updates AppState. The manifest `recordingInterruptedBySleep` flag is set by the caller
    /// (AppDelegate) via an async `Task` spawned after this method returns.
    ///
    /// Returns the URL of the flushed audio file, or nil if not recording.
    func synchronousFlushForSleep() -> URL? {
        guard isRecording, let service = systemAudioService else {
            Log.recording.info("[Sleep] synchronousFlushForSleep: not recording, skipping")
            return nil
        }
        let url = service.synchronousFlushForSleep()
        Log.recording.info("[Sleep] synchronousFlushForSleep: chunk closed at \(url?.path ?? "nil")")
        return url
    }

    /// Stops capture after a mid-session error or system sleep without deleting
    /// the in-progress chunks, so the meeting stays recoverable. Returns its id.
    func releaseForRecovery() async -> UUID? {
        guard isRecording else { return nil }

        let recordingId = currentRecordingId
        _ = try? await systemAudioService?.stopCapture()
        systemAudioService = nil
        onRealtimeAudioData = nil // Only now: capture has stopped (ADR-0013 D1).
        outputURL = nil
        isRecording = false
        startTime = nil
        currentRecordingId = nil
        inProgressDirectoryURL = nil
        chunkURLs = []
        Log.recording.info("Meeting recording released for recovery")
        return recordingId
    }

    // MARK: - Cancel Recording

    func cancelRecording() async {
        guard isRecording else { return }

        Log.recording.info("Canceling meeting recording...")

        let capturedRecordingId = currentRecordingId
        _ = try? await systemAudioService?.stopCapture()
        systemAudioService = nil
        onRealtimeAudioData = nil // Only now: capture has stopped (ADR-0013 D1).
        outputURL = nil
        isRecording = false
        startTime = nil
        currentRecordingId = nil
        inProgressDirectoryURL = nil
        chunkURLs = []

        // Remove the entire in-progress directory (chunks + manifest + any stitched output).
        if let recordingId = capturedRecordingId {
            if let store = try? makeStore() {
                try? await store.cleanup(recordingId: recordingId)
            }
        }

        Log.recording.info("Meeting recording canceled")
    }

    // MARK: - Chunk Rotation Handling (RLR-M3b)

    /// Fired by `SystemAudioCaptureService` on `fileWriteQueue` whenever a chunk rotates.
    /// Spawns an async Task to (a) append a new ChunkEntry for the freshly-opened chunk and
    /// (b) finalize the closed chunk's metadata. Manifest writes are best-effort; failures
    /// are logged but do not abort the recording.
    private func handleChunkRotated(
        closedIndex: Int,
        closedURL _: URL,
        closedAt: Date,
        byteCount: Int64,
        durationSeconds: Double,
        directoryURL: URL
    ) {
        let newIndex = closedIndex + 1
        let newURL = directoryURL.appendingPathComponent(Self.chunkFilename(forIndex: newIndex))

        // Mutate our chunkURLs list synchronously on whatever queue this fires from.
        // SystemAudioCaptureService fires from fileWriteQueue; appending to chunkURLs is safe
        // because every other reader (stopRecording / cancelRecording) only runs after the
        // capture service is shut down. Concurrent writers do not exist.
        chunkURLs.append(newURL)

        guard let recordingId = currentRecordingId else { return }
        Task { [weak self] in
            guard let makeStore = self?.makeStore else { return }
            do {
                let store = try makeStore()
                guard var manifest = try await store.readManifest(for: recordingId) else { return }
                // Update closed entry (1-based → 0-based index)
                let closedIdx0 = closedIndex - 1
                if manifest.chunks.indices.contains(closedIdx0) {
                    manifest.chunks[closedIdx0].closedAt = closedAt
                    manifest.chunks[closedIdx0].byteCount = byteCount
                    manifest.chunks[closedIdx0].durationSeconds = durationSeconds
                }
                // Append entry for the new (now active) chunk, idempotently
                if !manifest.chunks.contains(where: { $0.index == newIndex }) {
                    manifest.chunks.append(
                        InProgressRecordingManifest.ChunkEntry(
                            index: newIndex,
                            filename: Self.chunkFilename(forIndex: newIndex),
                            byteCount: 0,
                            durationSeconds: 0,
                            closedAt: nil
                        )
                    )
                }
                manifest.lastWriteAt = Date()
                try await store.writeManifest(manifest, for: recordingId)
            } catch {
                Log.recording.warning("[ChunkRotate] manifest update failed: \(error.localizedDescription)")
            }
        }
    }

    /// Stable filename format for chunk files. Padded to 3 digits to keep
    /// `contentsOfDirectory` order stable up to 999 chunks (= 83 h at 5 min).
    static func chunkFilename(forIndex index: Int) -> String {
        String(format: "chunk_%03d.wav", index)
    }

    /// 2-channel (mic, system) file in the in-progress directory, for speaker labels.
    static let tracksFilename = "tracks.wav"

    // MARK: - Get Recording Data
}

// MARK: - Errors

enum MeetingRecorderError: LocalizedError {
    case fileCreationFailed
    case permissionDenied
    case recordingFailed

    var errorDescription: String? {
        switch self {
        case .fileCreationFailed:
            String(localized: "Failed to create recording file")
        case .permissionDenied:
            String(localized: "Screen recording permission required for meeting capture")
        case .recordingFailed:
            String(localized: "Failed to start recording")
        }
    }
}
