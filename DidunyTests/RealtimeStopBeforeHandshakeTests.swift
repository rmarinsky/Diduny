@testable import Diduny
import Foundation
import XCTest

/// DICT-2: a Stop that comes before the realtime handshake leaves no live session behind.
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
    func test_voiceStopDuringConnectDisconnectsSharedService() async {
        let delegate = AppDelegate()
        let fake = SuspendingRealtimeService()
        delegate.realtimeTranscriptionService = fake
        let token = UUID()
        delegate.voiceRealtimeConnectToken = token
        delegate.voiceRealtimeConnectTask = Task { _ = try? await fake.connect() }
        await waitFor { fake.isWaitingInConnect }

        let result = await delegate.stopVoiceRealtimeSession(finalize: false)

        XCTAssertEqual(fake.disconnectCalls, 1)
        XCTAssertEqual(result.text, "")
        XCTAssertNil(delegate.voiceRealtimeConnectToken)
        XCTAssertNil(delegate.voiceRealtimeConnectTask)
        fake.releaseConnect()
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
    func test_translationStopDuringConnectDisconnects() async {
        let delegate = AppDelegate()
        let fake = SuspendingRealtimeService()
        delegate.realtimeTranscriptionService = fake
        delegate.translationRealtimeConnectToken = UUID()
        delegate.translationRealtimeConnectionTask = Task { _ = try? await fake.connect() }
        await waitFor { fake.isWaitingInConnect }

        _ = await delegate.stopTranslationRealtimeSession(finalize: false)

        XCTAssertEqual(fake.disconnectCalls, 1)
        XCTAssertNil(delegate.translationRealtimeConnectToken)
        fake.releaseConnect()
        XCTAssertFalse(delegate.translationRealtimeSessionEnabled)
    }

    @MainActor
    func test_translationStopWithoutAConnectLeavesTheSharedServiceAlone() async {
        let delegate = AppDelegate()
        let fake = SuspendingRealtimeService()
        delegate.realtimeTranscriptionService = fake
        _ = await delegate.stopTranslationRealtimeSession(finalize: false)
        XCTAssertEqual(fake.disconnectCalls, 0)
    }

    /// Recording A was stopped and recording B started: A's late connect failure leaves B's audio delivery alone;
    /// a failure of the current recording still clears it.
    @MainActor
    func test_lateTranslationFailureDoesNotClearNextRecordingAudio() {
        let delegate = AppDelegate()
        let mode: RecordingMode = .translation(targetLanguage: "EN")
        let tokenA = UUID()
        let tokenB = UUID()
        delegate.translationRealtimeConnectToken = tokenB
        delegate.audioRecorder.onRealtimeAudioData = { _ in }
        delegate.translationRealtimeSessionEnabled = true

        delegate.handleTranslationRealtimeConnectFailure(URLError(.timedOut), connectToken: tokenA, mode: mode)
        XCTAssertNotNil(delegate.audioRecorder.onRealtimeAudioData)
        XCTAssertTrue(delegate.translationRealtimeSessionEnabled)
        XCTAssertNil(delegate.translationRealtimeConnectionError)

        delegate.handleTranslationRealtimeConnectFailure(URLError(.timedOut), connectToken: tokenB, mode: mode)
        XCTAssertNil(delegate.audioRecorder.onRealtimeAudioData)
        XCTAssertFalse(delegate.translationRealtimeSessionEnabled)
        XCTAssertNotNil(delegate.translationRealtimeConnectionError)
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

    @MainActor
    func test_cancelledConnectTaskNeverOpensSocket() async throws {
        let server = try LocalRealtimeServer(proxyReadyDelay: .seconds(1))
        let box = PortBox()
        box.port = try await server.start()
        defer { server.stop() }
        let service = makeService(box)
        let started = Date()
        let connect = Task { try await service.connect() }
        connect.cancel()
        await service.disconnect()
        do {
            try await connect.value
            XCTFail("a cancelled connect must not succeed")
        } catch {}
        XCTAssertLessThan(Date().timeIntervalSince(started), 1)
        await waitFor { server.openConnections == 0 }
        XCTAssertEqual(server.openConnections, 0)
    }

    @MainActor
    func test_disconnectWhileWaitingForProxyReadyFailsAtOnce() async throws {
        let server = try LocalRealtimeServer(proxyReadyDelay: nil)
        let box = PortBox()
        box.port = try await server.start()
        defer { server.stop() }
        let service = makeService(box)
        let connect = Task { try await service.connect() }
        await waitFor(5) { server.configsReceived == 1 }
        let disconnected = Date()
        await service.disconnect()
        do {
            try await connect.value
            XCTFail("the connect must fail after disconnect")
        } catch {}
        XCTAssertLessThan(Date().timeIntervalSince(disconnected), 1)
        await waitFor { server.openConnections == 0 }
        XCTAssertEqual(server.openConnections, 0)
    }

    @MainActor
    func test_staleConnectFailureDoesNotDisconnectNewerSession() async throws {
        let silent = try LocalRealtimeServer(proxyReadyDelay: nil)
        let ready = try LocalRealtimeServer()
        let box = PortBox()
        let silentPort = try await silent.start()
        let readyPort = try await ready.start()
        defer {
            silent.stop()
            ready.stop()
        }
        let service = makeService(box)
        box.port = silentPort
        let first = Task { try await service.connect() }
        await waitFor(5) { silent.configsReceived == 1 }
        await service.disconnect()
        _ = try? await first.value

        box.port = readyPort
        try await service.connect()
        try await Task.sleep(for: .seconds(1))
        XCTAssertEqual(ready.openConnections, 1, "the newer session stays connected")
        await service.disconnect()
    }
}
