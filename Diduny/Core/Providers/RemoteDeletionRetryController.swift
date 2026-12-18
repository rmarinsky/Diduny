import Foundation

/// Retries provider-side deletes about every 5 minutes, only while some wait (IDLE-12). Before, a 300 s
/// timer ran for the app's whole life, also with an empty queue.
@MainActor
final class RemoteDeletionRetryController {
    static let retryInterval: TimeInterval = 300

    private let queue: RemoteDeletionQueue
    private let scheduler: BackgroundActivityScheduling
    private let identifier: String
    private var refreshes = 0

    init(
        queue: RemoteDeletionQueue,
        scheduler: BackgroundActivityScheduling = SystemBackgroundActivityScheduler(),
        identifier: String = "\(Bundle.main.bundleIdentifier ?? "ua.com.rmarinsky.diduny").remoteDeletionRetry"
    ) {
        self.queue = queue
        self.scheduler = scheduler
        self.identifier = identifier
    }

    /// Drains what is due now, then keeps retrying while the queue holds entries.
    func start() async {
        await queue.setPendingObserver { [weak self] _ in
            // Read the state again on the main actor: notifications may arrive in any order.
            Task { @MainActor in await self?.refresh() }
        }
        await queue.process()
        await refresh()
    }

    func refresh() async {
        refreshes += 1
        let current = refreshes
        let pending = await queue.hasPending
        guard current == refreshes else { return } // A newer refresh read a newer state.
        if pending {
            guard !scheduler.isRunning else { return }
            let queue = queue
            scheduler.start(identifier: identifier, interval: Self.retryInterval, tolerance: 60, qos: .utility) { done in
                Task {
                    await queue.process()
                    done()
                }
            }
        } else {
            scheduler.stop()
        }
    }
}
