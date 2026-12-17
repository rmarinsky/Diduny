@testable import Diduny
import Foundation
import XCTest

/// MOD-1: the idle timer and use counter shared by Parakeet and the speaker model.
final class IdleModelUnloaderTests: XCTestCase {
    /// A sleep that waits until the test advances it; a cancelled timer ends with `CancellationError`.
    private final class ManualClock: @unchecked Sendable {
        private let lock = NSLock()
        private var waiters: [(id: UUID, seconds: TimeInterval, continuation: CheckedContinuation<Void, Error>)] = []
        private var requested: [TimeInterval] = []

        var pendingCount: Int { lock.withLock { waiters.count } }
        var requestedIntervals: [TimeInterval] { lock.withLock { requested } }

        func sleep(_ seconds: TimeInterval) async throws {
            let id = UUID()
            try await withTaskCancellationHandler {
                try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
                    let cancelled = lock.withLock { () -> Bool in
                        if Task.isCancelled { return true }
                        waiters.append((id, seconds, continuation))
                        requested.append(seconds)
                        return false
                    }
                    if cancelled { continuation.resume(throwing: CancellationError()) }
                }
            } onCancel: {
                let continuation = lock.withLock { () -> CheckedContinuation<Void, Error>? in
                    guard let index = waiters.firstIndex(where: { $0.id == id }) else { return nil }
                    return waiters.remove(at: index).continuation
                }
                continuation?.resume(throwing: CancellationError())
            }
        }

        /// Wakes every waiting sleep.
        func advance() {
            let woken = lock.withLock { () -> [CheckedContinuation<Void, Error>] in
                defer { waiters.removeAll() }
                return waiters.map(\.continuation)
            }
            woken.forEach { $0.resume() }
        }
    }

    private final class Counter: @unchecked Sendable {
        private let lock = NSLock()
        private var count = 0
        var value: Int { lock.withLock { count } }
        func increment() { lock.withLock { count += 1 } }
    }

    private final class Interval: @unchecked Sendable {
        private let lock = NSLock()
        private var seconds: TimeInterval?
        init(_ seconds: TimeInterval?) { self.seconds = seconds }
        var value: TimeInterval? {
            get { lock.withLock { seconds } }
            set { lock.withLock { seconds = newValue } }
        }
    }

    private var center: NotificationCenter!
    private var clock: ManualClock!
    private var unloads: Counter!
    private var interval: Interval!

    override func setUp() {
        super.setUp()
        center = NotificationCenter()
        clock = ManualClock()
        unloads = Counter()
        interval = Interval(60)
    }

    private func makeUnloader(unload: (@Sendable () async -> Void)? = nil) -> IdleModelUnloader {
        let clock = clock!, unloads = unloads!, interval = interval!
        return IdleModelUnloader(
            name: "test",
            interval: { interval.value },
            sleep: { try await clock.sleep($0) },
            notificationCenter: center,
            pressureMonitor: nil,
            unload: unload ?? { unloads.increment() }
        )
    }

    private func waitUntil(_ condition: () -> Bool, timeout: TimeInterval = 2) async {
        let deadline = Date().addingTimeInterval(timeout)
        while !condition(), Date() < deadline {
            try? await Task.sleep(for: .milliseconds(2))
        }
    }

    /// Lets scheduled tasks run, then wakes the timers and lets the unload run.
    private func advance() async {
        await waitUntil { clock.pendingCount > 0 }
        clock.advance()
        try? await Task.sleep(for: .milliseconds(50))
    }

    func test_unloadsAfterInterval() async {
        let unloader = makeUnloader()
        unloader.modelLoaded()
        await advance()
        XCTAssertEqual(unloads.value, 1)
        XCTAssertEqual(clock.requestedIntervals, [60])
    }

    func test_neverUnloadsDuringUse() async {
        let unloader = makeUnloader()
        unloader.modelLoaded()
        await waitUntil { clock.pendingCount > 0 }
        unloader.beginUse()
        await waitUntil { clock.pendingCount == 0 } // the timer was cancelled
        clock.advance()
        try? await Task.sleep(for: .milliseconds(50))
        XCTAssertEqual(unloads.value, 0)
        XCTAssertFalse(unloader.isIdle)

        unloader.endUse()
        await advance()
        XCTAssertEqual(unloads.value, 1)
    }

    func test_twoUsesUnloadOnlyAfterTheLast() async {
        let unloader = makeUnloader()
        unloader.beginUse()
        unloader.beginUse()
        unloader.endUse()
        try? await Task.sleep(for: .milliseconds(30))
        XCTAssertEqual(clock.pendingCount, 0)
        unloader.endUse()
        await advance()
        XCTAssertEqual(unloads.value, 1)
    }

    func test_holdBlocksUnload() async {
        let unloader = makeUnloader()
        unloader.beginHold()
        unloader.modelLoaded()
        try? await Task.sleep(for: .milliseconds(30))
        XCTAssertEqual(clock.pendingCount, 0)
        XCTAssertFalse(unloader.isIdle)
        await unloader.unloadNowIfIdle(force: true)
        XCTAssertEqual(unloads.value, 0)

        unloader.endHold()
        await advance()
        XCTAssertEqual(unloads.value, 1)
    }

    func test_endHoldWithoutBeginIsNoOp() async {
        let unloader = makeUnloader()
        unloader.endHold()
        try? await Task.sleep(for: .milliseconds(30))
        XCTAssertEqual(clock.pendingCount, 0)
        XCTAssertTrue(unloader.isIdle)
        // A second begin does not need two ends.
        unloader.beginHold()
        unloader.beginHold()
        unloader.endHold()
        XCTAssertTrue(unloader.isIdle)
    }

    func test_keepLoadedNeverSchedules() async {
        interval.value = nil
        let unloader = makeUnloader()
        unloader.modelLoaded()
        unloader.beginUse()
        unloader.endUse()
        unloader.beginHold()
        unloader.endHold()
        try? await Task.sleep(for: .milliseconds(50))
        clock.advance()
        try? await Task.sleep(for: .milliseconds(30))
        XCTAssertEqual(clock.pendingCount, 0)
        XCTAssertEqual(unloads.value, 0)
        XCTAssertFalse(unloader.hasPendingTimerForTesting)
    }

    func test_policyChangeReschedules() async {
        let unloader = makeUnloader()
        unloader.modelLoaded()
        await waitUntil { clock.pendingCount == 1 }
        interval.value = 30
        center.post(name: .whisperModelUnloadPolicyChanged, object: nil)
        await waitUntil { clock.requestedIntervals.count == 2 }
        XCTAssertEqual(clock.requestedIntervals, [60, 30])
        XCTAssertEqual(clock.pendingCount, 1) // the 60 s timer was cancelled
        clock.advance()
        try? await Task.sleep(for: .milliseconds(50))
        XCTAssertEqual(unloads.value, 1)

        // Changing to "Keep loaded" cancels a pending timer.
        unloader.modelLoaded()
        await waitUntil { clock.pendingCount == 1 }
        interval.value = nil
        center.post(name: .whisperModelUnloadPolicyChanged, object: nil)
        await waitUntil { clock.pendingCount == 0 }
        XCTAssertFalse(unloader.hasPendingTimerForTesting)
        XCTAssertEqual(unloads.value, 1)
    }

    func test_memoryPressureWarningRespectsKeepLoaded() async {
        interval.value = nil
        let unloader = makeUnloader()
        await unloader.unloadNowIfIdle(force: false)
        XCTAssertEqual(unloads.value, 0)
        interval.value = 300
        await unloader.unloadNowIfIdle(force: false)
        XCTAssertEqual(unloads.value, 1)
    }

    func test_memoryPressureCriticalUnloadsIdle() async {
        interval.value = nil
        let unloader = makeUnloader()
        await unloader.unloadNowIfIdle(force: true)
        XCTAssertEqual(unloads.value, 1)
    }

    func test_memoryPressureNeverUnloadsInUse() async {
        let unloader = makeUnloader()
        unloader.beginUse()
        await unloader.unloadNowIfIdle(force: true)
        await unloader.unloadNowIfIdle(force: false)
        XCTAssertEqual(unloads.value, 0)
        unloader.endUse()
    }

    func test_registeredPressureHandlerReachesTheUnloader() async {
        let monitor = ModelMemoryPressureMonitor(startsSource: false)
        let unloads = unloads!
        let unloader = IdleModelUnloader(
            name: "test", interval: { 60 }, sleep: { _ in }, notificationCenter: center,
            pressureMonitor: monitor, unload: { unloads.increment() }
        )
        XCTAssertEqual(monitor.handlerCount, 1)
        monitor.dispatch(critical: false)
        await waitUntil { unloads.value == 1 }
        XCTAssertEqual(unloads.value, 1)
        withExtendedLifetime(unloader) {}
    }

    func test_monitorDropsReleasedOwners() {
        let monitor = ModelMemoryPressureMonitor(startsSource: false)
        var owner: NSObject? = NSObject()
        monitor.register(owner: owner!) { _ in }
        XCTAssertEqual(monitor.handlerCount, 1)
        owner = nil
        XCTAssertEqual(monitor.handlerCount, 0)
    }

    /// The owner re-checks `isIdle` inside its actor: a use that starts after the timer fired keeps the model.
    func test_unloadClosureRechecksIdle() async {
        actor FakeOwner {
            var loaded = true
            var unloader: IdleModelUnloader?
            func set(_ unloader: IdleModelUnloader) { self.unloader = unloader }
            func unloadIfIdle() {
                unloader?.beginUse() // a use starts before the owner's check
                guard unloader?.isIdle == true else { return }
                loaded = false
            }
        }
        let owner = FakeOwner()
        let unloader = makeUnloader { await owner.unloadIfIdle() }
        await owner.set(unloader)
        unloader.modelLoaded()
        await advance()
        let stillLoaded = await owner.loaded
        XCTAssertTrue(stillLoaded)
    }

    func test_unloaderIsReleasedWhileATimerIsPending() async {
        weak var weakUnloader: IdleModelUnloader?
        do {
            let unloader = makeUnloader()
            weakUnloader = unloader
            unloader.modelLoaded()
            await waitUntil { clock.pendingCount == 1 }
        }
        XCTAssertNil(weakUnloader)
        clock.advance()
        try? await Task.sleep(for: .milliseconds(30))
        XCTAssertEqual(unloads.value, 0)
    }
}
