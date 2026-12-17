@testable import Diduny
import CoreAudio
import XCTest

/// SC2: which HAL listeners the observer keeps, and that changes end in one debounced call.
@MainActor
final class CoreAudioProcessActivityObserverTests: XCTestCase {
    /// In-memory HAL: objects, bundle ids, and the listeners registered on them.
    final class FakeHAL: AudioHALListening, @unchecked Sendable {
        struct Listener {
            let object: AudioObjectID
            let selector: AudioObjectPropertySelector
            let scope: AudioObjectPropertyScope
            let queue: DispatchQueue
            let block: AudioObjectPropertyListenerBlock
        }

        var hasProcessList = true
        var processes: [AudioObjectID: String] = [:]
        var devices: [AudioObjectID] = [50, 51]
        private(set) var listeners: [Listener] = []
        private(set) var adds = 0
        private(set) var removes = 0

        func hasProperty(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress) -> Bool {
            address.mSelector != kAudioHardwarePropertyProcessObjectList || hasProcessList
        }

        func objectIDs(of _: AudioObjectID, _ address: AudioObjectPropertyAddress) -> [AudioObjectID]? {
            switch address.mSelector {
            case kAudioHardwarePropertyProcessObjectList: hasProcessList ? processes.keys.sorted() : nil
            case kAudioHardwarePropertyDevices: devices
            default: nil
            }
        }

        func bundleID(ofProcess object: AudioObjectID) -> String? { processes[object] }

        func addListener(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress,
                         _ queue: DispatchQueue, _ block: @escaping AudioObjectPropertyListenerBlock) -> OSStatus {
            adds += 1
            listeners.append(Listener(object: object, selector: address.mSelector, scope: address.mScope, queue: queue, block: block))
            return noErr
        }

        func removeListener(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress,
                            _: DispatchQueue, _ block: @escaping AudioObjectPropertyListenerBlock) -> OSStatus {
            removes += 1
            listeners.removeAll {
                $0.object == object && $0.selector == address.mSelector && $0.scope == address.mScope
            }
            return noErr
        }

        func on(_ object: AudioObjectID) -> [Listener] { listeners.filter { $0.object == object } }

        /// Calls every listener of `selector` on `object` the way the HAL does: on its queue.
        func emit(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector) {
            for listener in listeners where listener.object == object && listener.selector == selector {
                var address = AudioObjectPropertyAddress(mSelector: selector, mScope: listener.scope, mElement: kAudioObjectPropertyElementMain)
                let block = listener.block
                listener.queue.async { withUnsafePointer(to: &address) { block(1, $0) } }
            }
        }
    }

    private let system = CoreAudioProcessActivityObserver.systemObject
    private let zoom: AudioObjectID = 100
    private let spotify: AudioObjectID = 101
    private let chromeHelper: AudioObjectID = 102

    private func observer(_ hal: FakeHAL, debounce: TimeInterval = 0.05) -> CoreAudioProcessActivityObserver {
        CoreAudioProcessActivityObserver(hal: hal, debounce: debounce, isSupportedProcess: MeetingJoinMonitor.isSupportedApplicationBundle)
    }

    /// Lets the observer's queue run what `emit` sent.
    private func settle(_ observer: CoreAudioProcessActivityObserver) {
        _ = observer.registeredCount
    }

    @MainActor
    func test_addsListenersOnlyForSupportedProcesses() {
        let hal = FakeHAL()
        hal.processes = [zoom: "us.zoom.xos", spotify: "com.spotify.client"]
        let observer = observer(hal)
        observer.start {}
        defer { observer.stop() }
        let onZoom = hal.on(zoom).map { "\($0.selector)/\($0.scope)" }.sorted()
        XCTAssertEqual(onZoom.count, 3)
        XCTAssertTrue(hal.on(zoom).contains { $0.selector == kAudioProcessPropertyIsRunning })
        XCTAssertTrue(hal.on(zoom).contains { $0.selector == kAudioProcessPropertyDevices && $0.scope == kAudioObjectPropertyScopeInput })
        XCTAssertTrue(hal.on(zoom).contains { $0.selector == kAudioProcessPropertyDevices && $0.scope == kAudioObjectPropertyScopeOutput })
        XCTAssertTrue(hal.on(spotify).isEmpty)
        XCTAssertFalse(hal.listeners.contains { $0.selector == kAudioProcessPropertyIsRunningInput || $0.selector == kAudioProcessPropertyIsRunningOutput })
    }

    @MainActor
    func test_processListChangeAddsNewAndRemovesGone() {
        let hal = FakeHAL()
        hal.processes = [zoom: "us.zoom.xos"]
        let observer = observer(hal)
        observer.start {}
        defer { observer.stop() }
        XCTAssertEqual(hal.on(zoom).count, 3)
        hal.processes = [chromeHelper: "com.google.Chrome.helper"]
        hal.emit(system, kAudioHardwarePropertyProcessObjectList)
        settle(observer)
        XCTAssertTrue(hal.on(zoom).isEmpty)
        XCTAssertEqual(hal.on(chromeHelper).count, 3)
    }

    @MainActor
    func test_twoNotificationsWithinDebounceCallOnChangeOnce() async throws {
        let hal = FakeHAL()
        hal.processes = [zoom: "us.zoom.xos"]
        let observer = observer(hal)
        var calls = 0
        observer.start { calls += 1 }
        defer { observer.stop() }
        hal.emit(zoom, kAudioProcessPropertyIsRunning)
        hal.emit(system, kAudioHardwarePropertyProcessObjectList)
        try await Task.sleep(for: .milliseconds(250))
        XCTAssertEqual(calls, 1)
    }

    @MainActor
    func test_stopRemovesEveryListener() async throws {
        let hal = FakeHAL()
        hal.processes = [zoom: "us.zoom.xos"]
        let observer = observer(hal)
        var calls = 0
        observer.start { calls += 1 }
        let blocks = hal.listeners
        observer.stop()
        observer.stop()
        XCTAssertEqual(hal.adds, hal.removes)
        XCTAssertTrue(hal.listeners.isEmpty)
        // A callback the HAL had already queued does nothing.
        for listener in blocks {
            var address = AudioObjectPropertyAddress(mSelector: listener.selector, mScope: listener.scope, mElement: kAudioObjectPropertyElementMain)
            let block = listener.block
            listener.queue.async { withUnsafePointer(to: &address) { block(1, $0) } }
        }
        try await Task.sleep(for: .milliseconds(200))
        XCTAssertEqual(calls, 0)
    }

    @MainActor
    func test_withoutProcessListUsesDeviceListenersOnly() {
        let hal = FakeHAL()
        hal.hasProcessList = false
        hal.processes = [zoom: "us.zoom.xos"]
        let observer = observer(hal)
        observer.start {}
        defer { observer.stop() }
        let selectors = Set(hal.listeners.map(\.selector))
        XCTAssertEqual(selectors, [kAudioHardwarePropertyDevices, kAudioHardwarePropertyDefaultInputDevice,
                                   kAudioHardwarePropertyServiceRestarted, kAudioDevicePropertyDeviceIsRunningSomewhere])
        XCTAssertEqual(hal.listeners.filter { $0.selector == kAudioDevicePropertyDeviceIsRunningSomewhere }.map(\.object).sorted(), [50, 51])
    }

    @MainActor
    func test_serviceRestartReRegistersEverything() {
        let hal = FakeHAL()
        hal.processes = [zoom: "us.zoom.xos"]
        let observer = observer(hal)
        observer.start {}
        defer { observer.stop() }
        let before = hal.listeners.count
        hal.emit(system, kAudioHardwarePropertyServiceRestarted)
        settle(observer)
        XCTAssertEqual(hal.listeners.count, before)
        XCTAssertEqual(hal.removes, before)
        XCTAssertEqual(hal.adds, before * 2)
    }

    @MainActor
    func test_deviceListChangeFollowsTheDevices() {
        let hal = FakeHAL()
        let observer = observer(hal)
        observer.start {}
        defer { observer.stop() }
        hal.devices = [51, 52]
        hal.emit(system, kAudioHardwarePropertyDevices)
        settle(observer)
        let running = hal.listeners.filter { $0.selector == kAudioDevicePropertyDeviceIsRunningSomewhere }.map(\.object).sorted()
        XCTAssertEqual(running, [51, 52])
    }
}
