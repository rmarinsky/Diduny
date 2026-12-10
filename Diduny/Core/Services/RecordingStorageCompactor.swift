import Foundation

/// Shrinks the library in the background, one recording at a time, with
/// `RecordingsLibraryStorage.compactStoredAudio`: after a transcript is saved, a minute after
/// launch (this backfills a whole library after an update) and every 15 minutes.
///
/// Light on the Mac: works only while nothing records or transcribes, runs the encoder at
/// background priority, stops it within a second when a recording or a transcription starts,
/// waits while the Mac is hot (thermal state serious or critical), and pauses between files.
@MainActor
final class RecordingStorageCompactor {
    private let storage: RecordingsLibraryStorage
    private let isIdle: @MainActor () -> Bool
    private let thermalState: () -> ProcessInfo.ThermalState
    private let pause: Duration
    private let gap: Duration
    private var pass: Task<Void, Never>?
    private var passRequested = false
    /// Tried in this session and not finished; not retried until the next launch.
    private var gaveUp: Set<UUID> = []
    private var observer: NSObjectProtocol?
    private var timer: Timer?

    init(
        storage: RecordingsLibraryStorage = .shared,
        isIdle: @escaping @MainActor () -> Bool,
        thermalState: @escaping () -> ProcessInfo.ThermalState = { ProcessInfo.processInfo.thermalState },
        pause: Duration = .seconds(60),
        gap: Duration = .seconds(2)
    ) {
        self.storage = storage
        self.isIdle = isIdle
        self.thermalState = thermalState
        self.pause = pause
        self.gap = gap
    }

    func start() {
        guard observer == nil else { return }
        observer = NotificationCenter.default.addObserver(
            forName: .recordingTranscriptCompleted, object: storage, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated { self?.schedule() }
        }
        timer = Timer.scheduledTimer(withTimeInterval: 15 * 60, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.schedule() }
        }
        schedule(after: .seconds(60))
    }

    /// The encoder may run: nothing records or transcribes and the Mac is not hot.
    var mayWork: Bool {
        isIdle() && thermalState().rawValue < ProcessInfo.ThermalState.serious.rawValue
    }

    /// Starts a pass, or makes the running one look again when it ends.
    func schedule(after delay: Duration = .zero) {
        guard pass == nil else {
            passRequested = true
            return
        }
        pass = Task { [weak self] in
            if delay > .zero { try? await Task.sleep(for: delay) }
            await self?.runPass()
            self?.pass = nil
        }
    }

    /// Compacts every candidate, one at a time. Returns when none is left.
    func runPass() async {
        repeat {
            passRequested = false
            while !Task.isCancelled,
                  let id = storage.compactionCandidates().first(where: { !gaveUp.contains($0) })
            {
                guard mayWork else {
                    try? await Task.sleep(for: pause)
                    continue
                }
                let outcome = await storage.compactStoredAudio(id: id) { [weak self] in self?.mayWork ?? false }
                if Self.givesUp(after: outcome, stillCandidate: storage.compactionCandidates().contains(id)) {
                    gaveUp.insert(id)
                }
                try? await Task.sleep(for: gap)
            }
        } while passRequested && !Task.isCancelled
    }

    /// An encoder stopped because work started is tried again this session; a real failure is not.
    static func givesUp(after outcome: AudioCompactionOutcome, stillCandidate: Bool) -> Bool {
        switch outcome {
        case .deferred: false
        case .failed: true
        case .done: stillCandidate
        }
    }
}
