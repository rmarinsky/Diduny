import Foundation

/// An energy-aware repeating clock for maintenance work: the system picks the moment within the tolerance
/// and may run it late on battery (SC5, perf spec 01).
protocol BackgroundActivityScheduling: AnyObject {
    /// Repeats `work` about every `interval` (± tolerance) at the system's choice; `work` calls `done`.
    func start(identifier: String, interval: TimeInterval, tolerance: TimeInterval,
               qos: QualityOfService, work: @escaping (_ done: @escaping () -> Void) -> Void)
    func stop()
    var isRunning: Bool { get }
}

/// `NSBackgroundActivityScheduler` (XPC Activity; no entitlement).
final class SystemBackgroundActivityScheduler: BackgroundActivityScheduling {
    private var scheduler: NSBackgroundActivityScheduler?

    var isRunning: Bool { scheduler != nil }

    func start(identifier: String, interval: TimeInterval, tolerance: TimeInterval,
               qos: QualityOfService, work: @escaping (_ done: @escaping () -> Void) -> Void) {
        stop()
        let scheduler = NSBackgroundActivityScheduler(identifier: identifier)
        scheduler.repeats = true
        scheduler.interval = interval
        scheduler.tolerance = tolerance
        scheduler.qualityOfService = qos
        scheduler.schedule { completion in
            work { completion(.finished) }
        }
        self.scheduler = scheduler
    }

    func stop() {
        scheduler?.invalidate()
        scheduler = nil
    }
}
