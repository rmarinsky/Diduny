@testable import Diduny
import XCTest

/// NET-4: every terminal path cancels what it started (ping loop, benchmark socket).
final class NetTerminalPathTests: XCTestCase {
    private func waitFor(_ timeout: TimeInterval = 3, _ condition: () -> Bool) async {
        let deadline = Date().addingTimeInterval(timeout)
        while !condition(), Date() < deadline {
            try? await Task.sleep(for: .milliseconds(10))
        }
    }

    private final class Statuses: @unchecked Sendable {
        private let lock = NSLock()
        private var list: [RealtimeConnectionStatus] = []
        var all: [RealtimeConnectionStatus] { lock.withLock { list } }
        func add(_ status: RealtimeConnectionStatus) { lock.withLock { list.append(status) } }
    }

    private func makeService(port: UInt16) -> CloudRealtimeService {
        CloudRealtimeService(proxyBaseURL: { "http://127.0.0.1:\(port)" }, accessToken: { nil }, cachedUsage: { nil })
    }

    // MARK: a. Ping loop

    @MainActor
    func test_pingLoopRunsWhileConnectedAndStopsOnDisconnect() async throws {
        let server = try LocalRealtimeServer()
        let port = try await server.start()
        defer { server.stop() }
        let service = makeService(port: port)
        try await service.connect()
        XCTAssertTrue(service.isPingLoopRunningForTesting)
        await service.disconnect()
        XCTAssertFalse(service.isPingLoopRunningForTesting)
    }

    /// The server drops the first connection without a close frame: the service reconnects (2 s) and pings again.
    @MainActor
    func test_reconnectRestartsPing() async throws {
        let server = try LocalRealtimeServer(dropsAfterReady: 1)
        let port = try await server.start()
        defer { server.stop() }
        let service = makeService(port: port)
        let statuses = Statuses()
        service.setConnectionHandlers(onError: nil, onConnectionStatusChanged: { statuses.add($0) })
        try await service.connect()
        await waitFor(6) {
            let all = statuses.all
            guard let reconnecting = all.firstIndex(of: .reconnecting(attempt: 1)) else { return false }
            return all[(reconnecting + 1)...].contains(.connected)
        }
        XCTAssertTrue(statuses.all.contains(.reconnecting(attempt: 1)), "statuses: \(statuses.all)")
        XCTAssertEqual(statuses.all.last, .connected)
        XCTAssertTrue(service.isPingLoopRunningForTesting)
        await service.disconnect()
    }

    /// A session the proxy ends with 1001 Going Away does not reconnect and pings nothing.
    @MainActor
    func test_pingLoopStopsAfter1001Close() async throws {
        let server = try LocalRealtimeServer(closeAfterReady: 1001)
        let port = try await server.start()
        defer { server.stop() }
        let service = makeService(port: port)
        let statuses = Statuses()
        service.setConnectionHandlers(onError: nil, onConnectionStatusChanged: { statuses.add($0) })
        try? await service.connect()
        await waitFor { statuses.all.contains(.disconnected) && !service.isPingLoopRunningForTesting }
        XCTAssertTrue(statuses.all.contains(.disconnected), "statuses: \(statuses.all)")
        XCTAssertFalse(service.isPingLoopRunningForTesting, "a session closed with 1001 pings nothing")
        XCTAssertEqual(server.configsReceived, 1, "no reconnect after 1001")
        await service.disconnect()
    }
}
