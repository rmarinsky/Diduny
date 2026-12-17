import Foundation

/// Runs a process with its standard output and error collected, for the YouTube extractor (MOD-3).
/// Output is complete before the status is returned; a cancel terminates the process, also one that has
/// not started yet when the cancel arrives.
enum ProcessPipeRunner {
    struct Output {
        let status: Int32
        let standardOutput: Data
        let standardError: Data
    }

    /// The process could not be launched.
    struct LaunchFailed: Error {}

    /// Cancel arrives on any thread; the process may not be running yet.
    private final class Cancellation: @unchecked Sendable {
        private let lock = NSLock()
        private var cancelled = false
        private var process: Process?

        /// Called by onCancel: terminates a started process; a later start terminates at once.
        func cancel() {
            let running: Process? = lock.withLock {
                cancelled = true
                return process
            }
            if let running, running.isRunning { running.terminate() }
        }

        /// Called right after `run()`.
        func started(_ process: Process) {
            let terminateNow: Bool = lock.withLock {
                self.process = process
                return cancelled
            }
            if terminateNow, process.isRunning { process.terminate() }
        }
    }

    /// `onLine` gets each complete output line (both streams) without its newline, and the last unterminated part.
    /// `beforeRun` is a test hook called just before the process starts.
    static func run(
        executableURL: URL,
        arguments: [String],
        environment: [String: String]? = nil,
        currentDirectory: URL? = nil,
        onLine: (@Sendable (Data) -> Void)? = nil,
        beforeRun: (() -> Void)? = nil
    ) async throws -> Output {
        let process = Process()
        process.executableURL = executableURL
        process.arguments = arguments
        if let currentDirectory { process.currentDirectoryURL = currentDirectory }
        if let environment { process.environment = environment }
        let outputPipe = Pipe()
        let errorPipe = Pipe()
        process.standardOutput = outputPipe
        process.standardError = errorPipe
        let cancellation = Cancellation()

        return try await withTaskCancellationHandler {
            let outputTask = Task.detached(priority: .utility) {
                readAll(from: outputPipe.fileHandleForReading, onLine: onLine)
            }
            let errorTask = Task.detached(priority: .utility) {
                readAll(from: errorPipe.fileHandleForReading, onLine: onLine)
            }

            let terminationStatus: Int32
            do {
                terminationStatus = try await withCheckedThrowingContinuation {
                    (continuation: CheckedContinuation<Int32, Error>) in
                    process.terminationHandler = { terminatedProcess in
                        continuation.resume(returning: terminatedProcess.terminationStatus)
                    }
                    beforeRun?()
                    do {
                        try process.run()
                        cancellation.started(process)
                    } catch {
                        process.terminationHandler = nil
                        try? outputPipe.fileHandleForWriting.close()
                        try? errorPipe.fileHandleForWriting.close()
                        continuation.resume(throwing: LaunchFailed())
                    }
                }
            } catch {
                outputTask.cancel()
                errorTask.cancel()
                throw error
            }

            let output = await outputTask.value
            let error = await errorTask.value
            try Task.checkCancellation()
            return Output(status: terminationStatus, standardOutput: output, standardError: error)
        } onCancel: {
            cancellation.cancel()
        }
    }

    private static func readAll(from handle: FileHandle, onLine: (@Sendable (Data) -> Void)?) -> Data {
        var result = Data()
        var lineBuffer = Data()

        while !Task.isCancelled,
              let chunk = try? handle.read(upToCount: 64 * 1024),
              !chunk.isEmpty
        {
            result.append(chunk)
            guard let onLine else { continue }
            lineBuffer.append(chunk)
            while let newlineIndex = lineBuffer.firstIndex(of: 0x0A) {
                onLine(Data(lineBuffer.prefix(upTo: newlineIndex)))
                lineBuffer.removeSubrange(...newlineIndex)
            }
        }

        if let onLine, !lineBuffer.isEmpty {
            onLine(lineBuffer)
        }
        return result
    }
}
