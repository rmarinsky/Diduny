import Foundation

/// Idle timer and use counter for one local model (MOD-1, perf spec 03). The interval comes from the
/// "Unload local models after" setting (stored key `whisperModelUnloadPolicy`); nil = "Keep loaded".
/// The owner's `unload` closure must check `isIdle` again inside its own actor before it frees anything.
final class IdleModelUnloader: @unchecked Sendable {
    typealias Sleep = @Sendable (TimeInterval) async throws -> Void

    let name: String
    private let interval: @Sendable () -> TimeInterval?
    private let sleep: Sleep
    private let unload: @Sendable () async -> Void

    private let lock = NSLock()
    private var uses = 0
    private var isHeld = false
    private var timer: Task<Void, Never>?
    /// Bumped by every schedule and cancel: a timer that wakes up late must not unload.
    private var generation = 0
    private var policyObserver: NSObjectProtocol?
    private let notificationCenter: NotificationCenter

    init(
        name: String,
        interval: @escaping @Sendable () -> TimeInterval? = { SettingsStorage.shared.whisperModelUnloadPolicy.timeInterval },
        sleep: @escaping Sleep = { try await Task.sleep(for: .seconds($0)) },
        notificationCenter: NotificationCenter = .default,
        pressureMonitor: ModelMemoryPressureMonitor? = .shared,
        unload: @escaping @Sendable () async -> Void
    ) {
        self.name = name
        self.interval = interval
        self.sleep = sleep
        self.unload = unload
        self.notificationCenter = notificationCenter
        policyObserver = notificationCenter.addObserver(
            forName: .whisperModelUnloadPolicyChanged, object: nil, queue: nil
        ) { [weak self] _ in
            self?.policyChanged()
        }
        pressureMonitor?.register(owner: self) { [weak self] critical in
            guard let self else { return }
            Task { await self.unloadNowIfIdle(force: critical) }
        }
    }

    deinit {
        timer?.cancel()
        if let policyObserver { notificationCenter.removeObserver(policyObserver) }
    }

    /// No use and no recording hold.
    var isIdle: Bool {
        lock.withLock { uses == 0 && !isHeld }
    }

    /// A transcription, download or preparation starts using the model.
    func beginUse() {
        lock.withLock {
            uses += 1
            cancelTimerLocked()
        }
    }

    /// At the last use the idle timer starts.
    func endUse() {
        lock.withLock { uses = max(0, uses - 1) }
        scheduleIfIdle()
    }

    /// A recording that will need the model on Stop keeps it loaded until `endHold()`.
    func beginHold() {
        lock.withLock {
            isHeld = true
            cancelTimerLocked()
        }
    }

    /// No-op without a hold.
    func endHold() {
        let wasHeld = lock.withLock {
            defer { isHeld = false }
            return isHeld
        }
        if wasHeld { scheduleIfIdle() }
    }

    /// A load outside a use (a preload) finished: start the timer when idle.
    func modelLoaded() {
        scheduleIfIdle()
    }

    /// Memory pressure: frees an idle model now. `force` (critical pressure) ignores "Keep loaded".
    func unloadNowIfIdle(force: Bool) async {
        guard isIdle else { return }
        if !force, interval() == nil { return }
        lock.withLock { cancelTimerLocked() }
        Log.transcription.info("Local model \(self.name, privacy: .public) unload on memory pressure, critical=\(force, privacy: .public)")
        await unload()
    }

    var hasPendingTimerForTesting: Bool {
        lock.withLock { timer != nil }
    }

    // MARK: - Private

    private func policyChanged() {
        lock.withLock { cancelTimerLocked() }
        scheduleIfIdle()
    }

    private func scheduleIfIdle() {
        guard let interval = interval() else {
            lock.withLock { cancelTimerLocked() } // Keep loaded: never on a timer
            return
        }
        lock.withLock {
            guard uses == 0, !isHeld else { return }
            cancelTimerLocked()
            generation += 1
            let scheduled = generation
            let sleep = sleep
            timer = Task { [weak self] in
                do { try await sleep(interval) } catch { return }
                await self?.timerFired(generation: scheduled)
            }
        }
    }

    private func timerFired(generation scheduled: Int) async {
        let shouldUnload = lock.withLock {
            guard scheduled == generation, uses == 0, !isHeld else { return false }
            timer = nil
            return true
        }
        guard shouldUnload else { return }
        await unload()
    }

    private func cancelTimerLocked() {
        generation += 1
        timer?.cancel()
        timer = nil
    }
}

/// One app-wide memory-pressure source for the local models (Apple: `DispatchSource.makeMemoryPressureSource`).
/// The source starts on the first registration.
final class ModelMemoryPressureMonitor: @unchecked Sendable {
    static let shared = ModelMemoryPressureMonitor()

    typealias Handler = @Sendable (_ critical: Bool) -> Void

    private struct Entry {
        weak var owner: AnyObject?
        let handler: Handler
    }

    private let lock = NSLock()
    private var entries: [Entry] = []
    private var source: DispatchSourceMemoryPressure?
    private let startsSource: Bool

    /// `startsSource: false` in tests: only `dispatch(critical:)` calls the handlers.
    init(startsSource: Bool = true) {
        self.startsSource = startsSource
    }

    deinit {
        source?.cancel()
    }

    /// The handler runs while `owner` lives, on a utility queue.
    func register(owner: AnyObject, _ handler: @escaping Handler) {
        lock.withLock {
            entries.removeAll { $0.owner == nil }
            entries.append(Entry(owner: owner, handler: handler))
            startSourceLocked()
        }
    }

    var handlerCount: Int {
        lock.withLock { entries.filter { $0.owner != nil }.count }
    }

    /// Calls every live handler.
    func dispatch(critical: Bool) {
        let handlers = lock.withLock {
            entries.removeAll { $0.owner == nil }
            return entries.map(\.handler)
        }
        Log.transcription.info("Memory pressure: critical=\(critical, privacy: .public) handlers=\(handlers.count, privacy: .public)")
        handlers.forEach { $0(critical) }
    }

    private func startSourceLocked() {
        guard startsSource, source == nil else { return }
        let source = DispatchSource.makeMemoryPressureSource(
            eventMask: [.warning, .critical], queue: .global(qos: .utility)
        )
        source.setEventHandler { [weak self, weak source] in
            guard let self, let event = source?.data else { return }
            if event.contains(.critical) {
                dispatch(critical: true)
            } else if event.contains(.warning) {
                dispatch(critical: false)
            }
        }
        source.activate() // a dispatch source starts inactive
        self.source = source
    }
}
