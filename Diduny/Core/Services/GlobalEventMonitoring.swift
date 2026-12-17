import AppKit

/// Installs and removes `NSEvent` monitors (SC4). The live value calls AppKit; tests pass a fake that
/// records the masks, so which monitors a feature keeps can be checked without a real event.
@MainActor
protocol GlobalEventMonitoring {
    func addGlobal(_ mask: NSEvent.EventTypeMask, _ handler: @escaping (NSEvent) -> Void) -> Any?
    func addLocal(_ mask: NSEvent.EventTypeMask, _ handler: @escaping (NSEvent) -> NSEvent?) -> Any?
    func remove(_ monitor: Any)
}

struct NSEventMonitoring: GlobalEventMonitoring {
    /// Default arguments are built outside the main actor.
    nonisolated init() {}

    func addGlobal(_ mask: NSEvent.EventTypeMask, _ handler: @escaping (NSEvent) -> Void) -> Any? {
        NSEvent.addGlobalMonitorForEvents(matching: mask, handler: handler)
    }

    func addLocal(_ mask: NSEvent.EventTypeMask, _ handler: @escaping (NSEvent) -> NSEvent?) -> Any? {
        NSEvent.addLocalMonitorForEvents(matching: mask, handler: handler)
    }

    func remove(_ monitor: Any) {
        NSEvent.removeMonitor(monitor)
    }
}
