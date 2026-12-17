@testable import Diduny
import XCTest

/// NET-3: reconnects after a dropped ElevenLabs socket back off, retry network failures and stop on Stop.
final class ElevenLabsReconnectBackoffTests: XCTestCase {
    private let started = #"{"message_type":"session_started","session_id":"s1","config":{}}"#

    /// Cancellable sleep the test releases; records the requested delays.
    final class RetryClock: @unchecked Sendable {
        private let lock = NSLock()
        private var waiters: [CheckedContinuation<Void, Never>] = []
        private var requested: [TimeInterval] = []

        var delays: [TimeInterval] { lock.withLock { requested } }
        var waiting: Int { lock.withLock { waiters.count } }

        func sleep(_ delay: TimeInterval) async {
            await withTaskCancellationHandler {
                await withCheckedContinuation { continuation in
                    let resumeNow: Bool = lock.withLock {
                        requested.append(delay)
                        if Task.isCancelled { return true }
                        waiters.append(continuation)
                        return false
                    }
                    if resumeNow { continuation.resume() }
                }
            } onCancel: {
                self.release()
            }
        }

        func release() {
            let ready = lock.withLock {
                defer { waiters = [] }
                return waiters
            }
            ready.forEach { $0.resume() }
        }
    }

    final class FakePathTrigger: NetworkPathTrigger, @unchecked Sendable {
        private let lock = NSLock()
        private var waiters: [CheckedContinuation<Void, Never>] = []

        var waiting: Int { lock.withLock { waiters.count } }

        func pathBecameSatisfied() async {
            await withTaskCancellationHandler {
                await withCheckedContinuation { continuation in
                    let resumeNow: Bool = lock.withLock {
                        if Task.isCancelled { return true }
                        waiters.append(continuation)
                        return false
                    }
                    if resumeNow { continuation.resume() }
                }
            } onCancel: {
                self.fire()
            }
        }

        func fire() {
            let ready = lock.withLock {
                defer { waiters = [] }
                return waiters
            }
            ready.forEach { $0.resume() }
        }
    }

    final class Clock: @unchecked Sendable {
        private let lock = NSLock()
        private var value: TimeInterval = 0
        var now: TimeInterval {
            get { lock.withLock { value } }
            set { lock.withLock { value = newValue } }
        }
    }

    private final class Made: @unchecked Sendable {
        private let lock = NSLock()
        private var list: [FakeElevenLabsTransport] = []
        var all: [FakeElevenLabsTransport] { lock.withLock { list } }
        var count: Int { lock.withLock { list.count } }
        func add(_ transport: FakeElevenLabsTransport) { lock.withLock { list.append(transport) } }
    }

    private func waitUntil(_ timeout: TimeInterval = 2, _ condition: () -> Bool) async {
        let deadline = Date().addingTimeInterval(timeout)
        while !condition(), Date() < deadline {
            try? await Task.sleep(for: .milliseconds(5))
        }
    }

    /// `behaviour(index)` sets up the index-th socket (0 = the first connect).
    private func makeService(
        maxReconnects: Int,
        clock: RetryClock,
        trigger: FakePathTrigger = FakePathTrigger(),
        now: Clock = Clock(),
        random: Double = 1,
        made: Made,
        behaviour: @escaping (Int, FakeElevenLabsTransport) -> Void
    ) -> ElevenLabsRealtimeService {
        let keepalive = ManualTicker()
        return ElevenLabsRealtimeService(
            apiKey: "sk_TEST",
            maxReconnects: maxReconnects,
            reconnectOnDrop: true,
            sleep: { await keepalive.sleep($0) },
            retrySleep: { await clock.sleep($0) },
            now: { now.now },
            random: { random },
            pathTrigger: trigger
        ) { _ in
            let transport = FakeElevenLabsTransport()
            behaviour(made.count, transport)
            made.add(transport)
            return transport
        }
    }

    func test_backoffDelays() {
        let backoff = ReconnectBackoff()
        XCTAssertEqual((1 ... 8).map { backoff.delay(forAttempt: $0, random: { 1 }) }, [0, 1, 2, 4, 8, 16, 30, 30])
        XCTAssertEqual((1 ... 5).map { backoff.delay(forAttempt: $0, random: { 0 }) }, [0, 0.5, 1, 2, 4])
        for attempt in 2 ... 12 {
            let full = min(30, pow(2, Double(attempt - 2)))
            XCTAssertGreaterThanOrEqual(backoff.delay(forAttempt: attempt, random: { 0 }), full / 2)
        }
    }

    func test_dropAfterUnstableSessionBacksOff() async throws {
        let clock = RetryClock()
        let made = Made()
        // Every socket opens and drops at once.
        let service = makeService(maxReconnects: 8, clock: clock, made: made) { _, transport in
            transport.push(self.started)
            transport.drop()
        }
        var errors: [Error] = []
        service.setConnectionHandlers(onError: { errors.append($0) }, onConnectionStatusChanged: nil)
        try await service.connect()
        for expected in 1 ... 7 {
            await waitUntil { clock.waiting == 1 || !errors.isEmpty }
            XCTAssertEqual(clock.delays.count, expected)
            clock.release()
        }
        await waitUntil { !errors.isEmpty }
        XCTAssertEqual(clock.delays, [1, 2, 4, 8, 16, 30, 30])
        XCTAssertEqual(made.count, 9, "the first socket and 8 reconnects")
        XCTAssertEqual(errors.count, 1)
        XCTAssertEqual(errors.first as? ElevenLabsError, .network)
    }

    func test_stableSessionResetsCounter() async throws {
        let clock = RetryClock()
        let made = Made()
        let now = Clock()
        let service = makeService(maxReconnects: 5, clock: clock, now: now, made: made) { _, transport in
            transport.push(self.started)
        }
        try await service.connect()
        made.all[0].drop() // unstable: attempt 1, no wait
        await waitUntil { made.count == 2 }
        await waitUntil { made.all[1].isReceiving }
        now.now = 31 // the second session stays up 31 s
        made.all[1].drop()
        await waitUntil { made.count == 3 }
        XCTAssertEqual(made.count, 3)
        XCTAssertEqual(clock.delays, [], "after a stable session the next reconnect is immediate again")
        await service.disconnect()
    }

    func test_failedNetworkAttemptsRetryUntilMax() async throws {
        let clock = RetryClock()
        let made = Made()
        let service = makeService(maxReconnects: 3, clock: clock, made: made) { index, transport in
            if index == 0 { transport.push(self.started) } else { transport.drop() }
        }
        var errors: [Error] = []
        service.setConnectionHandlers(onError: { errors.append($0) }, onConnectionStatusChanged: nil)
        try await service.connect()
        made.all[0].drop()
        for _ in 0 ..< 2 {
            await waitUntil { clock.waiting == 1 }
            clock.release()
        }
        await waitUntil { !errors.isEmpty }
        XCTAssertEqual(made.count, 4, "3 attempts after the first socket")
        XCTAssertEqual(errors.count, 1)
        XCTAssertEqual(errors.first as? ElevenLabsError, .network)
    }

    func test_serverErrorDuringReconnectEndsWithoutRetry() async throws {
        let clock = RetryClock()
        let made = Made()
        let service = makeService(maxReconnects: 5, clock: clock, made: made) { index, transport in
            transport.push(index == 0 ? self.started : #"{"message_type":"rate_limited","error":"x"}"#)
        }
        var errors: [Error] = []
        service.setConnectionHandlers(onError: { errors.append($0) }, onConnectionStatusChanged: nil)
        try await service.connect()
        made.all[0].drop()
        await waitUntil { !errors.isEmpty }
        XCTAssertEqual(made.count, 2)
        XCTAssertEqual(errors.first as? ElevenLabsError, .rateLimited)
        XCTAssertEqual(clock.delays, [])
    }

    func test_pathSatisfiedWakesBackoffEarly() async throws {
        let clock = RetryClock()
        let trigger = FakePathTrigger()
        let made = Made()
        let service = makeService(maxReconnects: 5, clock: clock, trigger: trigger, made: made) { index, transport in
            if index == 0 || index == 2 { transport.push(self.started) } else { transport.drop() }
        }
        try await service.connect()
        made.all[0].drop() // attempt 1 fails at once; attempt 2 waits
        await waitUntil { clock.waiting == 1 && trigger.waiting == 1 }
        XCTAssertEqual(made.count, 2)
        trigger.fire()
        await waitUntil { made.count == 3 }
        XCTAssertEqual(made.count, 3, "the network came back: reconnect without waiting out the delay")
        await service.disconnect()
    }

    func test_disconnectDuringBackoffStopsLoop() async throws {
        let clock = RetryClock()
        let made = Made()
        let service = makeService(maxReconnects: 5, clock: clock, made: made) { index, transport in
            if index == 0 { transport.push(self.started) } else { transport.drop() }
        }
        try await service.connect()
        made.all[0].drop()
        await waitUntil { clock.waiting == 1 }
        await service.disconnect()
        try await Task.sleep(for: .milliseconds(100))
        XCTAssertEqual(made.count, 2, "no socket after disconnect")
        XCTAssertEqual(clock.waiting, 0)
    }

    /// No task keeps the service alive while it waits between reconnects. Keepalive uses a real (cancellable)
    /// sleep here: `ManualTicker` ignores cancellation, so its parked keepalive task would hold the service.
    func test_serviceIsReleasedAfterDisconnectDuringBackoff() async throws {
        let clock = RetryClock()
        let made = Made()
        weak var weakService: ElevenLabsRealtimeService?
        do {
            let service = ElevenLabsRealtimeService(
                apiKey: "sk_TEST",
                maxReconnects: 5,
                reconnectOnDrop: true,
                retrySleep: { await clock.sleep($0) },
                random: { 1 },
                pathTrigger: FakePathTrigger()
            ) { [started] _ in
                let transport = FakeElevenLabsTransport()
                if made.count == 0 { transport.push(started) } else { transport.drop() }
                made.add(transport)
                return transport
            }
            weakService = service
            try await service.connect()
            made.all[0].drop()
            await waitUntil { clock.waiting == 1 }
            await service.disconnect()
        }
        await waitUntil { weakService == nil }
        XCTAssertNil(weakService)
    }
}
