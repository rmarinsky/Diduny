@testable import Diduny
import Foundation

/// A realtime service whose `connect` waits until the test releases it; counts calls (DICT-2).
final class SuspendingRealtimeService: RealtimeTranscriptionProtocol, @unchecked Sendable {
    var onTokensReceived: (([RealtimeToken]) -> Void)?
    var onSegmentBoundary: ((RealtimeSegmentBoundary) -> Void)?

    private let lock = NSLock()
    private var waiter: CheckedContinuation<Void, Error>?
    private var _connectCalls = 0
    private var _disconnectCalls = 0
    private var _clearCallbacksCalls = 0

    var connectCalls: Int { lock.withLock { _connectCalls } }
    var disconnectCalls: Int { lock.withLock { _disconnectCalls } }
    var clearCallbacksCalls: Int { lock.withLock { _clearCallbacksCalls } }
    var isWaitingInConnect: Bool { lock.withLock { waiter != nil } }
    /// When set, `connect` returns (or throws) at once instead of waiting.
    var immediateConnect: Result<Void, Error>?

    func setConnectionHandlers(onError _: ((Error) -> Void)?, onConnectionStatusChanged _: ((RealtimeConnectionStatus) -> Void)?) {}

    func connect(
        languageHints _: [String], strictLanguageHints _: Bool, audioConfig _: RealtimeAudioConfig,
        translationConfig _: RealtimeTranslationConfig?, enableSpeakerDiarization _: Bool
    ) async throws {
        if let immediateConnect {
            lock.withLock { _connectCalls += 1 }
            return try immediateConnect.get()
        }
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            lock.withLock {
                _connectCalls += 1
                waiter = continuation
            }
        }
    }

    /// Lets the waiting `connect` return, or throw `error`.
    func releaseConnect(throwing error: Error? = nil) {
        let continuation = lock.withLock {
            defer { waiter = nil }
            return waiter
        }
        if let error { continuation?.resume(throwing: error) } else { continuation?.resume() }
    }

    func sendAudioData(_: Data) {}

    func finalize(profile _: RealtimeFinalizeProfile) async -> RealtimeFinalizeResult { .skipped }

    func disconnect() async {
        lock.withLock { _disconnectCalls += 1 }
    }

    func clearCallbacks() {
        lock.withLock { _clearCallbacksCalls += 1 }
    }
}
