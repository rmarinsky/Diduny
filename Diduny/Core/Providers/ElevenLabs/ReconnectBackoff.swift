import Foundation
import Network

/// Exponential backoff with "equal jitter" for live reconnects (NET-3). The first reconnect stays immediate.
struct ReconnectBackoff {
    var base: TimeInterval = 1
    var cap: TimeInterval = 30

    /// Attempt 1 → 0 s; attempt n ≥ 2 → d/2 + random·d/2 with d = min(cap, base·2^(n-2)); `random` is in 0…1.
    func delay(forAttempt attempt: Int, random: () -> Double) -> TimeInterval {
        guard attempt >= 2 else { return 0 }
        let exponent = min(attempt - 2, 30)
        let full = min(cap, base * pow(2, Double(exponent)))
        let unit = min(max(random(), 0), 1)
        return full / 2 + unit * full / 2
    }
}

/// Wakes a backoff wait early when the network comes back. Only a retry trigger, never a precondition.
protocol NetworkPathTrigger: Sendable {
    /// Returns on the next change of the network path from not satisfied to satisfied, or when cancelled.
    func pathBecameSatisfied() async
}

/// `NWPathMonitor` created for one wait and cancelled after it: no monitor runs while connected.
final class NWPathMonitorTrigger: NetworkPathTrigger {
    private final class Once: @unchecked Sendable {
        private let lock = NSLock()
        private var continuation: CheckedContinuation<Void, Never>?
        private var done = false
        private var sawUnsatisfied = false

        func install(_ continuation: CheckedContinuation<Void, Never>) {
            let resumeNow: Bool = lock.withLock {
                if done { return true }
                self.continuation = continuation
                return false
            }
            if resumeNow { continuation.resume() }
        }

        func path(_ status: NWPath.Status) {
            let ready: Bool = lock.withLock {
                if status != .satisfied { sawUnsatisfied = true; return false }
                return sawUnsatisfied
            }
            if ready { finish() }
        }

        func finish() {
            let waiting: CheckedContinuation<Void, Never>? = lock.withLock {
                guard !done else { return nil }
                done = true
                defer { continuation = nil }
                return continuation
            }
            waiting?.resume()
        }
    }

    func pathBecameSatisfied() async {
        let monitor = NWPathMonitor()
        let once = Once()
        monitor.pathUpdateHandler = { once.path($0.status) }
        monitor.start(queue: DispatchQueue(label: "ua.com.rmarinsky.diduny.reconnect.path"))
        await withTaskCancellationHandler {
            await withCheckedContinuation { once.install($0) }
        } onCancel: {
            once.finish()
        }
        monitor.cancel()
    }
}
