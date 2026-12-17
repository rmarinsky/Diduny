import AppKit
@testable import Diduny

/// Records the monitors a feature installs (SC4); nothing reaches AppKit.
@MainActor
final class FakeEventMonitoring: GlobalEventMonitoring {
    enum Kind { case global, local }

    struct Installed {
        let token: Int
        let kind: Kind
        let mask: NSEvent.EventTypeMask
    }

    private(set) var installed: [Installed] = []
    private(set) var removedCount = 0
    private var next = 0

    func addGlobal(_ mask: NSEvent.EventTypeMask, _ handler: @escaping (NSEvent) -> Void) -> Any? {
        add(.global, mask)
    }

    func addLocal(_ mask: NSEvent.EventTypeMask, _ handler: @escaping (NSEvent) -> NSEvent?) -> Any? {
        add(.local, mask)
    }

    func remove(_ monitor: Any) {
        guard let token = monitor as? Int else { return }
        installed.removeAll { $0.token == token }
        removedCount += 1
    }

    /// The masks installed now, of one kind.
    func masks(_ kind: Kind) -> [NSEvent.EventTypeMask] {
        installed.filter { $0.kind == kind }.map(\.mask)
    }

    private func add(_ kind: Kind, _ mask: NSEvent.EventTypeMask) -> Any? {
        next += 1
        installed.append(Installed(token: next, kind: kind, mask: mask))
        return next
    }
}
