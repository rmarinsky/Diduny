import CoreAudio
import Foundation

/// Something changed in who plays or records audio. Calls are coalesced (SC2, perf spec 01 IDLE-1).
@MainActor
protocol MeetingAudioActivitySource: AnyObject {
    /// `onChange` runs on the main queue, at most once per debounce window.
    func start(onChange: @escaping @MainActor () -> Void)
    /// Removes every listener; idempotent.
    func stop()
}

/// Thin seam over the HAL so the bookkeeping is unit-testable. `LiveAudioHAL` calls CoreAudio.
protocol AudioHALListening: AnyObject {
    func hasProperty(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress) -> Bool
    func objectIDs(of object: AudioObjectID, _ address: AudioObjectPropertyAddress) -> [AudioObjectID]?
    func bundleID(ofProcess object: AudioObjectID) -> String?
    func addListener(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress,
                     _ queue: DispatchQueue, _ block: @escaping AudioObjectPropertyListenerBlock) -> OSStatus
    func removeListener(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress,
                        _ queue: DispatchQueue, _ block: @escaping AudioObjectPropertyListenerBlock) -> OSStatus
}

final class LiveAudioHAL: AudioHALListening {
    func hasProperty(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress) -> Bool {
        var address = address
        return AudioObjectHasProperty(object, &address)
    }

    func objectIDs(of object: AudioObjectID, _ address: AudioObjectPropertyAddress) -> [AudioObjectID]? {
        var address = address
        var dataSize: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(object, &address, 0, nil, &dataSize) == noErr else { return nil }
        let count = Int(dataSize) / MemoryLayout<AudioObjectID>.size
        guard count > 0 else { return [] }
        var values = [AudioObjectID](repeating: kAudioObjectUnknown, count: count)
        let status = values.withUnsafeMutableBytes { buffer in
            AudioObjectGetPropertyData(object, &address, 0, nil, &dataSize, buffer.baseAddress!)
        }
        guard status == noErr else { return nil }
        return Array(values.prefix(Int(dataSize) / MemoryLayout<AudioObjectID>.size))
    }

    func bundleID(ofProcess object: AudioObjectID) -> String? {
        var address = AudioObjectPropertyAddress(
            mSelector: kAudioProcessPropertyBundleID,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )
        guard AudioObjectHasProperty(object, &address) else { return nil }
        var value: Unmanaged<CFString>?
        var dataSize = UInt32(MemoryLayout.size(ofValue: value))
        guard AudioObjectGetPropertyData(object, &address, 0, nil, &dataSize, &value) == noErr, let value else { return nil }
        let bundleID = value.takeRetainedValue() as String
        return bundleID.isEmpty ? nil : bundleID
    }

    func addListener(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress,
                     _ queue: DispatchQueue, _ block: @escaping AudioObjectPropertyListenerBlock) -> OSStatus {
        var address = address
        return AudioObjectAddPropertyListenerBlock(object, &address, queue, block)
    }

    func removeListener(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress,
                        _ queue: DispatchQueue, _ block: @escaping AudioObjectPropertyListenerBlock) -> OSStatus {
        var address = address
        return AudioObjectRemovePropertyListenerBlock(object, &address, queue, block)
    }
}

/// Listens to the HAL instead of polling it: the process list, devices, the default input, whether a device
/// runs, and for supported apps (browsers, call apps) whether their audio process runs and on which devices.
/// Every change ends in one debounced `onChange`. All bookkeeping runs on `queue`.
final class CoreAudioProcessActivityObserver: MeetingAudioActivitySource, @unchecked Sendable {
    private struct Registration {
        let object: AudioObjectID
        let address: AudioObjectPropertyAddress
        let block: AudioObjectPropertyListenerBlock
    }

    private struct Key: Hashable {
        let object: AudioObjectID
        let selector: AudioObjectPropertySelector
        let scope: AudioObjectPropertyScope
    }

    static let systemObject = AudioObjectID(kAudioObjectSystemObject)

    private let hal: AudioHALListening
    private let queue: DispatchQueue
    private let debounce: TimeInterval
    private let isSupportedProcess: (String) -> Bool

    // Touched only on `queue`.
    private var registrations: [Key: Registration] = [:]
    /// Process objects with listeners.
    private var listenedProcesses: Set<AudioObjectID> = []
    /// Process objects read and found unsupported (not read again while they live).
    private var ignoredProcesses: Set<AudioObjectID> = []
    private var listenedDevices: Set<AudioObjectID> = []
    private var onChange: (@MainActor () -> Void)?
    private var pending: DispatchWorkItem?
    private var generation = 0
    private var isStarted = false

    init(
        hal: AudioHALListening = LiveAudioHAL(),
        queue: DispatchQueue = DispatchQueue(label: "ua.com.rmarinsky.diduny.meeting-audio-activity"),
        debounce: TimeInterval = 0.25,
        isSupportedProcess: @escaping (String) -> Bool = MeetingJoinMonitor.isSupportedApplicationBundle
    ) {
        self.hal = hal
        self.queue = queue
        self.debounce = debounce
        self.isSupportedProcess = isSupportedProcess
    }

    /// The listeners in place now (tests).
    var registeredCount: Int { queue.sync { registrations.count } }

    func start(onChange: @escaping @MainActor () -> Void) {
        queue.sync {
            guard !isStarted else { return }
            isStarted = true
            generation += 1
            self.onChange = onChange
            registerAll()
        }
    }

    func stop() {
        queue.sync {
            guard isStarted else { return }
            isStarted = false
            generation += 1
            removeAll()
            pending?.cancel()
            pending = nil
            onChange = nil
        }
    }

    // MARK: - On the queue

    private static func address(_ selector: AudioObjectPropertySelector,
                                _ scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal) -> AudioObjectPropertyAddress {
        AudioObjectPropertyAddress(mSelector: selector, mScope: scope, mElement: kAudioObjectPropertyElementMain)
    }

    private var hasProcessList: Bool {
        hal.hasProperty(Self.systemObject, Self.address(kAudioHardwarePropertyProcessObjectList))
    }

    private func registerAll() {
        let system = Self.systemObject
        if hasProcessList {
            listen(system, kAudioHardwarePropertyProcessObjectList)
            refreshProcesses()
        }
        listen(system, kAudioHardwarePropertyDevices)
        listen(system, kAudioHardwarePropertyDefaultInputDevice)
        listen(system, kAudioHardwarePropertyServiceRestarted)
        refreshDevices()
    }

    private func removeAll() {
        for registration in registrations.values {
            _ = hal.removeListener(registration.object, registration.address, queue, registration.block)
        }
        registrations.removeAll()
        listenedProcesses.removeAll()
        ignoredProcesses.removeAll()
        listenedDevices.removeAll()
    }

    private func listen(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector,
                        _ scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal) {
        let key = Key(object: object, selector: selector, scope: scope)
        guard registrations[key] == nil else { return }
        let address = Self.address(selector, scope)
        let generation = generation
        let block: AudioObjectPropertyListenerBlock = { [weak self] _, _ in
            self?.handle(selector: selector, generation: generation)
        }
        guard hal.addListener(object, address, queue, block) == noErr else { return }
        registrations[key] = Registration(object: object, address: address, block: block)
    }

    private func removeListeners(of object: AudioObjectID) {
        for (key, registration) in registrations where key.object == object {
            _ = hal.removeListener(registration.object, registration.address, queue, registration.block)
            registrations[key] = nil
        }
    }

    private func handle(selector: AudioObjectPropertySelector, generation: Int) {
        // A callback queued before `stop()` (or before a restart) is ignored.
        guard isStarted, generation == self.generation else { return }
        switch selector {
        case kAudioHardwarePropertyProcessObjectList:
            refreshProcesses()
        case kAudioHardwarePropertyDevices:
            refreshDevices()
        case kAudioHardwarePropertyServiceRestarted:
            removeAll()
            registerAll()
        default:
            break
        }
        scheduleChange()
    }

    /// Adds listeners to new supported processes and removes them from gone ones. A process whose bundle
    /// id is not readable yet is tried again at the next list change.
    private func refreshProcesses() {
        let current = Set(hal.objectIDs(of: Self.systemObject, Self.address(kAudioHardwarePropertyProcessObjectList)) ?? [])
        for gone in listenedProcesses.subtracting(current) {
            removeListeners(of: gone)
        }
        listenedProcesses.formIntersection(current)
        ignoredProcesses.formIntersection(current)
        for object in current where !listenedProcesses.contains(object) && !ignoredProcesses.contains(object) {
            guard let bundleID = hal.bundleID(ofProcess: object) else { continue }
            guard isSupportedProcess(bundleID) else {
                ignoredProcesses.insert(object)
                continue
            }
            listenedProcesses.insert(object)
            // Probe on macOS 27 (afplay, output only): IsRunning and Devices fire, Devices on both scopes.
            // UNVERIFIED for a microphone start (owner check); the 30 s safety scan covers a miss.
            listen(object, kAudioProcessPropertyIsRunning)
            listen(object, kAudioProcessPropertyDevices, kAudioObjectPropertyScopeInput)
            listen(object, kAudioProcessPropertyDevices, kAudioObjectPropertyScopeOutput)
        }
    }

    private func refreshDevices() {
        let current = Set(hal.objectIDs(of: Self.systemObject, Self.address(kAudioHardwarePropertyDevices)) ?? [])
        for gone in listenedDevices.subtracting(current) {
            removeListeners(of: gone)
        }
        listenedDevices.formIntersection(current)
        for device in current where !listenedDevices.contains(device) {
            listenedDevices.insert(device)
            // Probe on macOS 27: IsRunningSomewhere fires on the global scope only (not input or output).
            listen(device, kAudioDevicePropertyDeviceIsRunningSomewhere)
        }
    }

    /// HAL sends two notifications per list change: one `onChange` per `debounce` window.
    private func scheduleChange() {
        pending?.cancel()
        let generation = generation
        let work = DispatchWorkItem { [weak self] in
            guard let self, isStarted, generation == self.generation, let onChange else { return }
            DispatchQueue.main.async { MainActor.assumeIsolated { onChange() } }
        }
        pending = work
        queue.asyncAfter(deadline: .now() + debounce, execute: work)
    }
}
