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

        // Readers run on dispatch queues (readabilityHandler), not on the Swift cooperative pool (MOD-3 b2).
        let outputReader = PipeReader(onLine: onLine)
        let errorReader = PipeReader(onLine: onLine)
        outputReader.start(outputPipe.fileHandleForReading)
        errorReader.start(errorPipe.fileHandleForReading)

        return try await withTaskCancellationHandler {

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
                outputReader.stop()
                errorReader.stop()
                throw error
            }

            // Both streams reach EOF before the status is used: the output is complete.
            let output = await outputReader.finished()
            let error = await errorReader.finished()
            try Task.checkCancellation()
            return Output(status: terminationStatus, standardOutput: output, standardError: error)
        } onCancel: {
            cancellation.cancel()
        }
    }

    /// Collects one pipe through `readabilityHandler`; empty data is EOF.
    final class PipeReader: @unchecked Sendable {
        private let lock = NSLock()
        private let onLine: (@Sendable (Data) -> Void)?
        private var data = Data()
        private var lineBuffer = Data()
        private var done = false
        private var waiter: CheckedContinuation<Data, Never>?
        private var handle: FileHandle?

        init(onLine: (@Sendable (Data) -> Void)?) {
            self.onLine = onLine
        }

        /// True while a handler is installed (tests check none is left).
        var isReading: Bool { lock.withLock { handle != nil } }

        func start(_ handle: FileHandle) {
            lock.withLock { self.handle = handle }
            handle.readabilityHandler = { [weak self] fileHandle in
                let chunk = fileHandle.availableData
                guard let self else {
                    fileHandle.readabilityHandler = nil
                    return
                }
                if chunk.isEmpty { self.stop() } else { self.append(chunk) }
            }
        }

        private func append(_ chunk: Data) {
            let lines: [Data] = lock.withLock {
                data.append(chunk)
                guard onLine != nil else { return [] }
                lineBuffer.append(chunk)
                var complete: [Data] = []
                while let newlineIndex = lineBuffer.firstIndex(of: 0x0A) {
                    complete.append(Data(lineBuffer.prefix(upTo: newlineIndex)))
                    lineBuffer.removeSubrange(...newlineIndex)
                }
                return complete
            }
            lines.forEach { onLine?($0) }
        }

        /// EOF (or a launch failure): removes the handler and wakes `finished()` once.
        func stop() {
            let (handle, tail, waiter, result): (FileHandle?, Data?, CheckedContinuation<Data, Never>?, Data) = lock.withLock {
                guard !done else { return (nil, nil, nil, data) }
                done = true
                let handle = self.handle
                self.handle = nil
                let tail = lineBuffer.isEmpty ? nil : lineBuffer
                lineBuffer = Data()
                defer { self.waiter = nil }
                return (handle, tail, self.waiter, data)
            }
            handle?.readabilityHandler = nil
            if let tail { onLine?(tail) }
            waiter?.resume(returning: result)
        }

        func finished() async -> Data {
            await withCheckedContinuation { continuation in
                let ready: Data? = lock.withLock {
                    if done { return data }
                    waiter = continuation
                    return nil
                }
                if let ready { continuation.resume(returning: ready) }
            }
        }
    }
}
