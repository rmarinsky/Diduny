@testable import Diduny
import Foundation
import XCTest

/// DICT-2: a Stop that comes before the realtime handshake leaves no live session behind.
/// Safety net first (today's behaviour); the fix adds the Stop-during-connect cases.
final class RealtimeStopBeforeHandshakeTests: XCTestCase {
    private func waitFor(_ timeout: TimeInterval = 2, _ condition: () -> Bool) async {
        let deadline = Date().addingTimeInterval(timeout)
        while !condition(), Date() < deadline {
            try? await Task.sleep(for: .milliseconds(10))
        }
    }

    // MARK: AppDelegate stop paths (state set as the connect start leaves it)

    @MainActor
    func test_normalStopAfterConnectDisconnectsOnce() async {
        let delegate = AppDelegate()
        let fake = SuspendingRealtimeService()
        delegate.realtimeTranscriptionService = fake
        delegate.voiceRealtimeSessionEnabled = true
        _ = await delegate.stopVoiceRealtimeSession(finalize: false)
        XCTAssertEqual(fake.disconnectCalls, 1)
        XCTAssertFalse(delegate.voiceRealtimeSessionEnabled)
    }

    @MainActor
    func test_voiceStopWithoutAConnectLeavesTheSharedServiceAlone() async {
        let delegate = AppDelegate()
        let fake = SuspendingRealtimeService()
        delegate.realtimeTranscriptionService = fake
        _ = await delegate.stopVoiceRealtimeSession(finalize: false)
        XCTAssertEqual(fake.disconnectCalls, 0)
    }

    @MainActor
    func test_translationStopWithoutAConnectLeavesTheSharedServiceAlone() async {
        let delegate = AppDelegate()
        let fake = SuspendingRealtimeService()
        delegate.realtimeTranscriptionService = fake
        _ = await delegate.stopTranslationRealtimeSession(finalize: false)
        XCTAssertEqual(fake.disconnectCalls, 0)
    }

    // MARK: CloudRealtimeService against a local server

    private final class PortBox: @unchecked Sendable {
        private let lock = NSLock()
        private var _port: UInt16 = 0
        var port: UInt16 {
            get { lock.withLock { _port } }
            set { lock.withLock { _port = newValue } }
        }
    }

    private func makeService(_ box: PortBox) -> CloudRealtimeService {
        CloudRealtimeService(
            proxyBaseURL: { "http://127.0.0.1:\(box.port)" },
            accessToken: { nil },
            cachedUsage: { nil }
        )
    }

    @MainActor
    func test_cloudConnectThenDisconnectClosesServerConnection() async throws {
        let server = try LocalRealtimeServer()
        let box = PortBox()
        box.port = try await server.start()
        defer { server.stop() }
        let service = makeService(box)
        try await service.connect()
        await waitFor { server.openConnections == 1 }
        await service.disconnect()
        await waitFor { server.openConnections == 0 }
        XCTAssertEqual(server.openConnections, 0)
    }

}
