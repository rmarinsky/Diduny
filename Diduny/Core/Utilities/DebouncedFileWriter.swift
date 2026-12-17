import Foundation
import os

/// File operations of a `DebouncedFileWriter`, replaceable in tests.
struct DebouncedFileSystem: Sendable {
    /// Creates the folder and writes atomically.
    var write: @Sendable (Data, URL) throws -> Void
    /// Removes the file; a missing file is no error.
    var remove: @Sendable (URL) throws -> Void

    static let live = DebouncedFileSystem(
        write: { data, url in
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try data.write(to: url, options: .atomic)
        },
        remove: { url in
            do {
                try FileManager.default.removeItem(at: url)
            } catch let error as CocoaError where error.code == .fileNoSuchFile {
                // Already gone.
            }
        }
    )
}

/// Keeps the system from killing the app (logout, automatic termination) while a write waits.
protocol TerminationGuard: Sendable {
    func begin(reason: String) -> AnyObject
    func end(_ token: AnyObject)
}

/// `ProcessInfo` activity that disables sudden and automatic termination. Info.plist allows both, so
/// without it the system may end the app at logout without `applicationWillTerminate`.
struct ProcessTerminationGuard: TerminationGuard {
    func begin(reason: String) -> AnyObject {
        ProcessInfo.processInfo.beginActivity(
            options: [.suddenTerminationDisabled, .automaticTerminationDisabled], reason: reason
        ) as AnyObject
    }

    func end(_ token: AnyObject) {
        guard let activity = token as? NSObjectProtocol else { return }
        ProcessInfo.processInfo.endActivity(activity)
    }
}

/// Holds back writes of a file that changes often and writes the newest snapshot `delay` seconds
/// after the first unsaved change (not after the last: steady typing must still write). Thread-safe.
/// `flushAll()` runs at quit, sleep and power-off (SC1, perf spec 01).
final class DebouncedFileWriter: @unchecked Sendable {
    /// nil = the file should not exist.
    typealias Snapshot = @Sendable () throws -> Data?

    private let url: URL
    private let delay: TimeInterval
    private let label: String
    private let scheduler: DelayScheduler
    private let termination: TerminationGuard
    private let fileSystem: DebouncedFileSystem
    private let onFailure: (@Sendable (Error) -> Void)?
    private let queue: DispatchQueue

    private let lock = NSLock()
    private var pending: Snapshot?
    private var timer: (any ScheduledWork)?
    private var token: AnyObject?

    private final class WeakWriter {
        weak var writer: DebouncedFileWriter?
        init(_ writer: DebouncedFileWriter) { self.writer = writer }
    }

    private static let registryLock = NSLock()
    nonisolated(unsafe) private static var registry: [WeakWriter] = []

    init(
        url: URL,
        delay: TimeInterval,
        label: String,
        scheduler: DelayScheduler = TaskDelayScheduler(),
        termination: TerminationGuard = ProcessTerminationGuard(),
        fileSystem: DebouncedFileSystem = .live,
        onFailure: (@Sendable (Error) -> Void)? = nil
    ) {
        self.url = url
        self.delay = delay
        self.label = label
        self.scheduler = scheduler
        self.termination = termination
        self.fileSystem = fileSystem
        self.onFailure = onFailure
        queue = DispatchQueue(label: "ua.com.rmarinsky.diduny.debounced-writer.\(label)")
        Self.registryLock.withLock {
            Self.registry.removeAll { $0.writer == nil }
            Self.registry.append(WeakWriter(self))
        }
    }

    deinit {
        timer?.cancel()
        if let token { termination.end(token) }
    }

    /// A change waits to be written.
    var hasPendingWrite: Bool {
        lock.withLock { pending != nil }
    }

    /// Replaces a waiting snapshot; the first unsaved change arms the timer, later ones do not push it back.
    /// Snapshots run on the writer's queue: capture values, not main-actor objects.
    func schedule(_ snapshot: @escaping Snapshot) {
        lock.lock()
        defer { lock.unlock() }
        pending = snapshot
        if token == nil { token = termination.begin(reason: "Saving \(label)") }
        guard timer == nil else { return }
        timer = scheduler.schedule(after: delay) { [weak self] in
            guard let self else { return }
            queue.async { try? self.performPending() }
        }
    }

    /// Writes `snapshot` now, replacing anything waiting.
    func writeNow(_ snapshot: @escaping Snapshot) throws {
        lock.withLock {
            pending = snapshot
            if token == nil { token = termination.begin(reason: "Saving \(label)") }
        }
        try flush()
    }

    /// Writes the waiting snapshot now; nothing happens when nothing waits. Not from the writer's queue.
    func flush() throws {
        dispatchPrecondition(condition: .notOnQueue(queue))
        var thrown: Error?
        queue.sync {
            do { try performPending() } catch { thrown = error }
        }
        if let thrown { throw thrown }
    }

    /// Flushes every live writer. Any thread; errors are logged.
    static func flushAll() {
        let writers = registryLock.withLock { registry.compactMap(\.writer) }
        for writer in writers {
            try? writer.flush()
        }
    }

    /// On the queue: takes the waiting snapshot and writes it (or removes the file for nil).
    private func performPending() throws {
        let snapshot: Snapshot? = lock.withLock {
            let snapshot = pending
            pending = nil
            timer?.cancel()
            timer = nil
            return snapshot
        }
        defer { releaseTokenIfClean() }
        guard let snapshot else { return }
        do {
            if let data = try snapshot() {
                try fileSystem.write(data, url)
            } else {
                try fileSystem.remove(url)
            }
        } catch {
            // Non-critical data: drop the snapshot so logout is never blocked.
            Log.app.error("[DebouncedFileWriter] \(self.label, privacy: .public) write failed")
            onFailure?(error)
            throw error
        }
    }

    private func releaseTokenIfClean() {
        let released: AnyObject? = lock.withLock {
            guard pending == nil, let token else { return nil }
            self.token = nil
            return token
        }
        if let released { termination.end(released) }
    }
}
