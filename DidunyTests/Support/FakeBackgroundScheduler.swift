@testable import Diduny
import Foundation

/// Records `start`/`stop`; `fire()` runs the work the way the system scheduler would.
final class FakeBackgroundScheduler: BackgroundActivityScheduling, @unchecked Sendable {
    private(set) var startCount = 0
    private(set) var stopCount = 0
    private(set) var interval: TimeInterval?
    private(set) var identifier: String?
    private(set) var doneCount = 0
    private var work: ((_ done: @escaping () -> Void) -> Void)?

    var isRunning: Bool { work != nil }

    func start(identifier: String, interval: TimeInterval, tolerance _: TimeInterval,
               qos _: QualityOfService, work: @escaping (_ done: @escaping () -> Void) -> Void) {
        startCount += 1
        self.identifier = identifier
        self.interval = interval
        self.work = work
    }

    func stop() {
        if work != nil { stopCount += 1 }
        work = nil
    }

    func fire() {
        work? { [weak self] in self?.doneCount += 1 }
    }
}
