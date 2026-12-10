import Foundation

enum AudioCompressionService {
    private static let minimumSizeForCompression = 1_000_000 // 1 MB

    /// Compresses a WAV file to FLAC using macOS's built-in `afconvert`.
    /// Returns the FLAC file URL on success, or the original WAV URL on failure.
    static func compressToFLAC(wavURL: URL) async -> URL {
        let fileSize = (try? FileManager.default.attributesOfItem(atPath: wavURL.path)[.size] as? Int) ?? 0
        guard fileSize >= minimumSizeForCompression else {
            Log.audio.info("FLAC compression skipped: file too small (\(fileSize) bytes)")
            return wavURL
        }

        let flacURL = wavURL.deletingPathExtension().appendingPathExtension("flac")

        do {
            try await runAfconvert(input: wavURL, output: flacURL)
            let flacSize = (try? FileManager.default.attributesOfItem(atPath: flacURL.path)[.size] as? Int) ?? 0
            let ratio = fileSize > 0 ? Double(flacSize) / Double(fileSize) : 1.0
            Log.audio
                .info(
                    "FLAC compression: \(fileSize) → \(flacSize) bytes (ratio \(String(format: "%.1f%%", ratio * 100)))"
                )
            return flacURL
        } catch {
            Log.audio.warning("FLAC compression failed, using original WAV: \(error.localizedDescription)")
            try? FileManager.default.removeItem(at: flacURL)
            return wavURL
        }
    }

    /// Compresses in-memory WAV data to FLAC.
    /// Returns FLAC data on success, or the original WAV data on failure.
    static func compressToFLAC(audioData: Data) async -> Data {
        guard audioData.count >= minimumSizeForCompression else {
            Log.audio.info("FLAC compression skipped: data too small (\(audioData.count) bytes)")
            return audioData
        }

        let tempDir = FileManager.default.temporaryDirectory
        let wavURL = tempDir.appendingPathComponent(UUID().uuidString + ".wav")
        let flacURL = wavURL.deletingPathExtension().appendingPathExtension("flac")

        defer {
            try? FileManager.default.removeItem(at: wavURL)
            try? FileManager.default.removeItem(at: flacURL)
        }

        do {
            try audioData.write(to: wavURL)
            try await runAfconvert(input: wavURL, output: flacURL)
            let flacData = try Data(contentsOf: flacURL)
            let ratio = audioData.count > 0 ? Double(flacData.count) / Double(audioData.count) : 1.0
            Log.audio
                .info(
                    "FLAC compression: \(audioData.count) → \(flacData.count) bytes (ratio \(String(format: "%.1f%%", ratio * 100)))"
                )
            return flacData
        } catch {
            Log.audio.warning("FLAC compression failed, using original WAV: \(error.localizedDescription)")
            return audioData
        }
    }

    /// The format a recording keeps after it is processed: AAC-LC in .m4a, 16 kHz, mono (channels
    /// mixed down), 32 kbit/s, about 14 MB an hour. Every engine reads it: Whisper and Parakeet
    /// decode it to 16 kHz PCM through `AudioConverter` (AVAudioFile), the cloud gets it as audio/mp4.
    static let libraryAACArguments = ["-f", "m4af", "-d", "aac@16000", "-c", "1", "--mix", "-b", "32000", "-s", "0"]

    /// Re-encodes `input` to `output` in `libraryAACArguments` at background priority.
    /// `shouldContinue` is asked every `watchdogInterval`; when it says no, the encoder stops and
    /// this throws `stoppedBecauseWorkStarted`, even if work later becomes allowed again.
    static func convertToLibraryAAC(
        input: URL,
        output: URL,
        shouldContinue: @escaping @MainActor () -> Bool = { true },
        watchdogInterval: Duration = .seconds(1)
    ) async throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/afconvert")
        process.arguments = libraryAACArguments + [input.path, output.path]
        process.qualityOfService = .background
        let stoppedBecauseWork = StopFlag()
        let watchdog = Watchdog()
        defer { watchdog.task?.cancel() }
        do {
            try await run(process, afterLaunch: {
                watchdog.task = Task {
                    while !Task.isCancelled {
                        try? await Task.sleep(for: watchdogInterval)
                        if Task.isCancelled { return }
                        if await shouldContinue() { continue }
                        stoppedBecauseWork.mark()
                        if process.isRunning { process.terminate() }
                        return
                    }
                }
            })
        } catch {
            if stoppedBecauseWork.isSet { throw CompressionError.stoppedBecauseWorkStarted }
            throw error
        }
    }

    // MARK: - Private

    private static func runAfconvert(input: URL, output: URL) async throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/afconvert")
        process.arguments = ["-f", "flac", "-d", "flac", input.path, output.path]
        try await run(process)
    }

    private static func run(_ process: Process, afterLaunch: (() -> Void)? = nil) async throws {
        let errorPipe = Pipe()
        process.standardError = errorPipe

        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            process.terminationHandler = { proc in
                if proc.terminationStatus == 0 {
                    continuation.resume()
                } else {
                    let errorData = errorPipe.fileHandleForReading.readDataToEndOfFile()
                    let errorMessage = String(data: errorData, encoding: .utf8) ?? "exit code \(proc.terminationStatus)"
                    continuation.resume(throwing: CompressionError.afconvertFailed(errorMessage))
                }
            }
            do {
                try process.run()
                afterLaunch?()
            } catch {
                continuation.resume(throwing: error)
            }
        }
    }

    enum CompressionError: Error, Equatable, LocalizedError {
        case afconvertFailed(String)
        case stoppedBecauseWorkStarted

        var errorDescription: String? {
            switch self {
            case let .afconvertFailed(message):
                String(localized: "afconvert failed: \(message)")
            case .stoppedBecauseWorkStarted:
                String(localized: "encoding stopped because work started")
            }
        }
    }

    /// Set from the watchdog Task, read from the process termination path.
    private final class StopFlag: @unchecked Sendable {
        private let lock = NSLock()
        private var value = false

        func mark() {
            lock.lock()
            value = true
            lock.unlock()
        }

        var isSet: Bool {
            lock.lock()
            defer { lock.unlock() }
            return value
        }
    }

    private final class Watchdog: @unchecked Sendable {
        var task: Task<Void, Never>?
    }
}
