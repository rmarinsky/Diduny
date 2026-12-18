import Foundation

/// What a session reports. The controller drops anything from a session that is no longer current (C5).
struct MeetingSessionCallbacks {
    var tokens: @MainActor @Sendable ([CoalescedTranscriptEvent]) -> Void
    var status: @MainActor @Sendable (RealtimeConnectionStatus) -> Void
    var error: @MainActor @Sendable (Error) -> Void
}

/// One live engine for one stretch of a meeting (ADR-0013 D1). Each has its own service instance.
@MainActor
protocol MeetingEngineSession: AnyObject {
    /// Fed by the fan-out on the audio queue, only while this session is current.
    nonisolated var audioConsumer: @Sendable (Data) -> Void { get }
    /// Connects or loads; returns when the engine can take audio.
    func start() async throws
    /// Finishes the tail, capped when `cap` is set, then disconnects. True when the engine confirmed the end.
    func finish(cap: Duration?) async -> Bool
    /// Disconnects at once and drops every callback.
    func cancel() async
}

/// Runs `MeetingSwitchMachine` against real sessions: one per target, the fan-out, the tail hand-over.
/// One per recording, on the main actor. Everything it does not own (capture, the file) a switch never touches.
@MainActor
final class MeetingEngineController {
    struct Environment {
        var readFrame: () -> Int
        var elapsed: () -> TimeInterval
        var turns: () -> Int
        var finalText: () -> String
        /// The pre-check; nil when the target may connect.
        var readiness: (MeetingEngineTarget) -> SwitchFailure?
        var makeSession: (MeetingEngineTarget, MeetingSessionCallbacks) -> MeetingEngineSession?
        var applyTokens: ([CoalescedTranscriptEvent]) -> Void
        var applyStatus: (RealtimeConnectionStatus) -> Void
        var applyError: (Error) -> Void
        /// The old engine's tail is in; closes its provisional text and turn.
        var closeTurn: () -> Void
        /// A live session became current, or the meeting went to Record only.
        var didCut: (MeetingEngineTarget) -> Void
        /// A new pair is now live.
        var commitPair: (TranslationLanguagePair) -> Void = { _ in }
        /// A meeting's Translate field changed at a cut; nil is Off.
        var commitTranslation: (TranslationLanguagePair?) -> Void = { _ in }
        /// Panel state changed.
        var didChange: (MeetingSwitchMachine) -> Void
        /// Delivers the panel tokens waiting in a coalescer (a Translate meeting, MEET-5): before a turn closes and
        /// at the end of Stop.
        var flushOverlay: () -> Void = {}
        /// Drops them: nothing may write text after a cancel.
        var dropOverlay: () -> Void = {}
    }

    static let tailCap: Duration = .seconds(2)
    /// Words this soon after a terminal drop are from before it.
    static let staleWordsWindow: TimeInterval = 1

    static func connectBudget(_ target: MeetingEngineTarget) -> Duration {
        target.engine == .whisper ? .seconds(45) : .seconds(15)
    }

    let fanOut: MeetingAudioFanOut
    private(set) var machine: MeetingSwitchMachine
    private let env: Environment
    private var sessions: [UInt64: MeetingEngineSession] = [:]
    private var connectTasks: [UInt64: Task<Void, Never>] = [:]
    /// Sessions in text order: the head writes, the others wait so a tail lands above the marker.
    private var textOrder: [UInt64] = []
    private var heldEvents: [UInt64: [[CoalescedTranscriptEvent]]] = [:]
    private var tail: Task<Void, Never>?
    private var spanOfSession: [UInt64: Int] = [:]
    /// Live text per span, snapshotted when its session has finished (D4).
    private(set) var liveTexts: [Int: String] = [:]
    private var snapshotLength = 0
    /// Frame where the running Diduny session started reconnecting; nil while connected.
    private var reconnectingSince: Int?
    /// `elapsed` at the last terminal drop.
    private var offlineAt: TimeInterval = 0
    private var lastFinishConfirmed = true
    private var isShutDown = false
    /// The pair a restarting session connects with; read by the session factory.
    private(set) var pendingPair: TranslationLanguagePair?
    /// A meeting's Translate pick waiting for its cut; `.some(nil)` turns translation off.
    private(set) var pendingTranslation: TranslationLanguagePair??
    /// What the current Diduny Cloud session of a meeting translates; a cut to any other target clears it.
    private(set) var liveTranslation: TranslationLanguagePair?
    /// What a session about to connect translates: the pending pick, else the current one.
    var sessionTranslation: TranslationLanguagePair? { pendingTranslation ?? liveTranslation }

    init(start: MeetingEngineTarget, afterStopEngine: EngineID, fanOut: MeetingAudioFanOut = MeetingAudioFanOut(), environment: Environment) {
        machine = MeetingSwitchMachine(start: start, afterStopEngine: afterStopEngine)
        self.fanOut = fanOut
        env = environment
    }

    /// The first engine: fed from now on and connecting in the background, because a recording never waits for
    /// the network (the service buffers until its socket is up). Returns when the connect has finished only with `wait`.
    func startInitial(wait: Bool = false) async {
        let task = beginInitial()
        if wait { await task?.value }
    }

    /// `startInitial` without waiting, callable where no `await` is possible (a dictation's first pick).
    @discardableResult
    func beginInitial() -> Task<Void, Never>? {
        guard let id = machine.runningID else { return nil }
        guard let session = env.makeSession(machine.running, callbacks(for: id)) else {
            markFailedRunning(id)
            return nil
        }
        sessions[id] = session
        spanOfSession[id] = 0
        textOrder = [id]
        fanOut.setConsumer(session.audioConsumer)
        // Holds the session: a connect returning after Stop must still be able to close what it opened.
        let task = Task { [weak self, session] in
            do {
                try await session.start()
                if self?.sessions[id] == nil { await session.cancel() }
                self?.initialConnectFinished(id)
            } catch {
                self?.initialConnectFailed(id, error)
            }
        }
        connectTasks[id] = task
        return task
    }

    // MARK: - Input

    func click(_ target: MeetingEngineTarget) {
        guard !isShutDown else { return }
        if !target.isLive { settleReconnect() }
        pendingPair = nil
        pendingTranslation = nil
        // A switch decides on fresh readiness (MEET-2).
        if target.isLive { EngineReadinessCache.shared.invalidate() }
        let failure = target.isLive ? env.readiness(target) : nil
        send(.click(target, failure: failure, at: cutPoint()))
    }

    /// Translate meeting's Between. The pair counts only from the cut; a failure or a newer click drops it.
    func restartLive(pair: TranslationLanguagePair) {
        guard !isShutDown, machine.running.isLive, !machine.isConnecting else { return }
        pendingPair = pair
        send(.restartLive(label: pair.shortLabel, failure: env.readiness(machine.running)))
    }

    /// A meeting's Translate field: the same restart, counted only from the cut.
    func restartLive(translation: TranslationLanguagePair?) {
        guard !isShutDown, machine.running.isLive, !machine.isConnecting else { return }
        pendingTranslation = .some(translation)
        let label = translation.map { String(localized: "translating \($0.shortLabel)") } ?? String(localized: "transcribing")
        send(.restartLive(label: label, failure: env.readiness(machine.running)))
    }

    /// `usageLimitExceeded` on connect or reconnect (D2 trigger 1). The client deadline, trigger 2, is deliberately
    /// not armed: it would end live text where today the socket continues, and that is Roman's call.
    func quotaExhausted() {
        guard !isShutDown else { return }
        settleReconnect()
        send(.quotaExhausted(at: cutPoint()))
    }

    /// Stop: cancels a pending switch, lets the tails land, then finishes the current engine.
    @discardableResult
    func shutdown(finalize: Bool) async -> Bool {
        guard !isShutDown else { return lastFinishConfirmed }
        settleReconnect()
        let endEffects = machine.handle(.end)
        endEffects.forEach(run)
        env.didChange(machine)
        guard finalize else {
            await cancelEverything()
            return true
        }
        isShutDown = true
        await tail?.value
        tail = nil
        var confirmed = true
        if let id = machine.runningID, let session = sessions[id] {
            confirmed = await session.finish(cap: nil)
            connectTasks[id]?.cancel()
            sessions[id] = nil
            snapshot(session: id)
        }
        // The current session is gone, so nothing adds after this: the panel has every token before Stop goes on.
        env.flushOverlay()
        fanOut.setConsumer(nil)
        return confirmed
    }

    /// Sleep, capture error, Cancel: no tail, nothing may write status or text from here on.
    private func cancelEverything() async {
        isShutDown = true
        env.dropOverlay()
        fanOut.setConsumer(nil)
        connectTasks.values.forEach { $0.cancel() }
        connectTasks = [:]
        tail?.cancel()
        tail = nil
        let open = Array(sessions.values)
        sessions = [:]
        textOrder = []
        heldEvents = [:]
        for session in open {
            await session.cancel()
        }
    }

    // MARK: - Machine

    private func cutPoint() -> MeetingCutPoint {
        MeetingCutPoint(frame: env.readFrame(), elapsed: env.elapsed(), turns: env.turns())
    }

    private func send(_ event: MeetingSwitchMachine.Event) {
        let before = machine.runningID
        if case .dropped(_, terminal: true, _) = event { offlineAt = env.elapsed() }
        let effects = machine.handle(event)
        for effect in effects {
            switch effect {
            case .stopCurrent:
                retire(before)
                env.applyStatus(.disconnected)
                env.didCut(machine.running)
                commitTranslation()
            case .cutTo:
                retire(before)
                if let pendingPair { env.commitPair(pendingPair) }
                env.applyStatus(.connected)
                env.didCut(machine.running)
                commitTranslation()
            default:
                run(effect)
            }
        }
        if !machine.isConnecting {
            pendingPair = nil
            pendingTranslation = nil
        }
        env.didChange(machine)
    }

    /// At a cut: the pending pick, or what the running session still translates (only Diduny Cloud does).
    private func commitTranslation() {
        let translation = pendingTranslation ?? (machine.running == .live(.didunyCloud) ? liveTranslation : nil)
        guard translation != liveTranslation else { return }
        liveTranslation = translation
        env.commitTranslation(translation)
    }

    private func run(_ effect: MeetingSwitchMachine.Effect) {
        switch effect {
        case let .startSession(id, target):
            startSwitch(id: id, target: target)
        case let .cancelSession(id):
            cancelPending(id)
        case .cutTo, .stopCurrent:
            break // Handled in `send`, which knows the old session.
        }
    }

    private func startSwitch(id: UInt64, target: MeetingEngineTarget) {
        guard let session = env.makeSession(target, callbacks(for: id)) else {
            send(.sessionFailed(id: id, .other))
            return
        }
        sessions[id] = session
        let budget = Self.connectBudget(target)
        connectTasks[id] = Task { [weak self] in
            await withTaskGroup(of: Void.self) { group in
                group.addTask { @MainActor [weak self, session] in
                    do {
                        try await session.start()
                        // Stale, or the controller is gone: this session disconnects itself.
                        guard let self, machine.pendingID == id, sessions[id] === session else {
                            await session.cancel()
                            return
                        }
                        sessionReady(id)
                    } catch {
                        self?.sessionFailed(id, error)
                    }
                }
                group.addTask { @MainActor [weak self] in
                    try? await Task.sleep(for: budget)
                    guard !Task.isCancelled else { return }
                    self?.sessionTimedOut(id)
                }
                await group.next()
                group.cancelAll()
            }
        }
    }

    /// The cut: frame and consumer in one lock section. A stale session disconnects itself.
    private func sessionReady(_ id: UInt64) {
        guard machine.pendingID == id, let session = sessions[id], !isShutDown else { return }
        settleReconnect()
        let frame = fanOut.setConsumer(session.audioConsumer, readFrame: env.readFrame)
        textOrder.append(id)
        spanOfSession[id] = machine.history.spans.count
        send(.sessionReady(id: id, at: MeetingCutPoint(frame: frame, elapsed: env.elapsed(), turns: env.turns())))
    }

    private func sessionFailed(_ id: UInt64, _ error: Error) {
        guard machine.pendingID == id else { return }
        cancelSessionObject(id)
        send(.sessionFailed(id: id, Self.failure(from: error, target: machine.selected)))
    }

    private func sessionTimedOut(_ id: UInt64) {
        guard machine.pendingID == id else { return }
        cancelSessionObject(id)
        send(.sessionFailed(id: id, .timedOut))
    }

    private func cancelPending(_ id: UInt64) {
        cancelSessionObject(id)
    }

    private func cancelSessionObject(_ id: UInt64) {
        connectTasks.removeValue(forKey: id)?.cancel()
        let session = sessions.removeValue(forKey: id)
        Task { await session?.cancel() }
    }

    /// The old engine finishes in the background, capped; new text waits until its tail is in.
    private func retire(_ id: UInt64?) {
        if machine.running.isLive == false {
            fanOut.setConsumer(nil)
        }
        guard let id, let session = sessions[id] else { return }
        connectTasks.removeValue(forKey: id)?.cancel()
        let previous = tail
        tail = Task { [weak self] in
            await previous?.value
            _ = await session.finish(cap: Self.tailCap)
            self?.tailFinished(id)
        }
    }

    private func tailFinished(_ id: UInt64) {
        guard !isShutDown || sessions[id] != nil else { return }
        sessions[id] = nil
        // The old engine's panel tokens land before its turn closes (MEET-5).
        env.flushOverlay()
        env.closeTurn()
        snapshot(session: id)
        _ = machine.handle(.tailFinished(turns: env.turns()))
        textOrder.removeAll { $0 == id }
        if let head = textOrder.first, let held = heldEvents.removeValue(forKey: head) {
            held.forEach { apply($0, from: head) }
        }
        env.didChange(machine)
    }

    private func snapshot(session id: UInt64) {
        guard let span = spanOfSession[id] else { return }
        let text = env.finalText()
        let added = String(text.dropFirst(snapshotLength)).trimmingCharacters(in: .whitespacesAndNewlines)
        snapshotLength = text.count
        if !added.isEmpty { liveTexts[span] = added }
    }

    // MARK: - Initial session

    private func initialConnectFinished(_ id: UInt64) {
        connectTasks[id] = nil
    }

    private func initialConnectFailed(_ id: UInt64, _ error: Error) {
        connectTasks[id] = nil
        guard !isShutDown, !Task.isCancelled, machine.runningID == id else { return }
        env.applyError(error)
        if case .usageLimitExceeded = error as? RealtimeTranscriptionError {
            quotaExhausted()
            return
        }
        markFailedRunning(id)
        env.applyStatus(.failed(error.localizedDescription))
    }

    private func markFailedRunning(_ id: UInt64) {
        send(.dropped(id: id, terminal: true, frame: env.readFrame()))
    }

    // MARK: - Session callbacks

    private func callbacks(for id: UInt64) -> MeetingSessionCallbacks {
        MeetingSessionCallbacks(
            tokens: { [weak self] events in self?.receive(events, from: id) },
            status: { [weak self] status in self?.receive(status, from: id) },
            error: { [weak self] error in self?.receive(error, from: id) }
        )
    }

    private func receive(_ events: [CoalescedTranscriptEvent], from id: UInt64) {
        guard sessions[id] != nil, textOrder.contains(id) else { return } // Stale or still connecting.
        if textOrder.first == id {
            apply(events, from: id)
        } else {
            heldEvents[id, default: []].append(events)
        }
    }

    private func apply(_ events: [CoalescedTranscriptEvent], from id: UInt64) {
        env.applyTokens(events)
        let hasWords = events.contains { event in
            if case let .tokens(tokens) = event { return tokens.contains { !$0.text.isEmpty } }
            return false
        }
        guard hasWords else { return }
        _ = machine.handle(.wordsArrived)
        // A server error can leave the session running with no new `.connected`. Words that come right after
        // the drop were only waiting in the coalescer.
        if machine.persistentNote == .offline, env.elapsed() - offlineAt >= Self.staleWordsWindow { send(.recovered(id: id)) }
    }

    private func receive(_ status: RealtimeConnectionStatus, from id: UInt64) {
        guard machine.runningID == id, sessions[id] != nil else { return }
        env.applyStatus(status)
        if case .connected = status, machine.persistentNote == .offline { send(.recovered(id: id)) }
        if let terminal = Self.dropSignal(status, engine: machine.running.engine) {
            let frame = reconnectingSince ?? env.readFrame()
            reconnectingSince = !terminal && machine.running.engine == .didunyCloud ? frame : nil
            send(.dropped(id: id, terminal: terminal, frame: frame))
        }
        if case .connected = status, let from = reconnectingSince {
            reconnectingSince = nil
            guard let lost = Self.lostAudio(from: from, to: env.readFrame()) else { return }
            // The text so far belongs before the gap; what comes from now on, after it.
            snapshot(session: id)
            send(.audioLost(id: id, from: lost.lowerBound, to: lost.upperBound))
            spanOfSession[id] = machine.history.spans.count - 1
        }
    }

    /// A cut or Stop while still reconnecting: from where it dropped, nothing was transcribed live.
    private func settleReconnect() {
        guard let from = reconnectingSince, let id = machine.runningID else { return }
        reconnectingSince = nil
        send(.audioLost(id: id, from: from, to: nil))
    }

    /// Diduny buffers the last `PreConnectAudioBuffer.defaultMaxBytes` (16 kHz mono s16le) while reconnecting and
    /// sends it after; anything older is lost. Nil when the buffer covered the whole reconnect.
    nonisolated static func lostAudio(from: Int, to: Int,
                                      bufferedFrames: Int = PreConnectAudioBuffer.defaultMaxBytes / 2) -> Range<Int>? {
        let end = to - bufferedFrames
        return end > from ? from ..< end : nil
    }

    private func receive(_ error: Error, from id: UInt64) {
        guard machine.runningID == id else { return }
        env.applyError(error)
        if case .usageLimitExceeded = error as? RealtimeTranscriptionError { quotaExhausted() }
    }

    // MARK: - Rules

    /// D2: a Diduny reconnect or any failure is a drop. ElevenLabs reconnects as its normal rotation (C21), so only a
    /// failure counts. Nil: not a drop. The value says whether it is terminal.
    nonisolated static func dropSignal(_ status: RealtimeConnectionStatus, engine: EngineID) -> Bool? {
        switch status {
        case .failed: true
        case .reconnecting: engine == .elevenLabs ? nil : false
        case .disconnected: engine == .didunyCloud ? false : nil
        case .connected, .connecting: nil
        }
    }

    nonisolated static func failure(from error: Error, target: MeetingEngineTarget) -> SwitchFailure {
        if case .usageLimitExceeded = error as? RealtimeTranscriptionError { return .noQuota }
        if error is ElevenLabsError { return .needsKey }
        if target.engine == .whisper { return .noModel(.whisper) }
        if (error as? URLError) != nil { return .noInternet }
        if case .connectionFailed = error as? RealtimeTranscriptionError { return .noInternet }
        return .other
    }

    /// Readiness to the failure line. `.notDownloaded` on Parakeet is not a failure (it is never live anyway).
    nonisolated static func failure(from readiness: EngineReadiness, engine: EngineID) -> SwitchFailure? {
        switch readiness {
        case .ready: nil
        case .notDownloaded: .noModel(engine)
        case .noQuota: .noQuota
        case .signedOut: .signedOut
        case .needsKey: .needsKey
        case .unsupportedHardware, .unavailable: .other
        }
    }
}
