@testable import Diduny
import Foundation
import XCTest

/// NET-1: realtime services share one session and are released after their socket ends.
final class CloudRealtimeSessionTests: XCTestCase {
    private final class Statuses: @unchecked Sendable {
        private let lock = NSLock()
        private var list: [RealtimeConnectionStatus] = []
        private var boundaries: [RealtimeSegmentBoundary] = []
        var all: [RealtimeConnectionStatus] { lock.withLock { list } }
        var segments: [RealtimeSegmentBoundary] { lock.withLock { boundaries } }
        func add(_ status: RealtimeConnectionStatus) { lock.withLock { list.append(status) } }
        func add(_ boundary: RealtimeSegmentBoundary) { lock.withLock { boundaries.append(boundary) } }
    }

    private func waitFor(_ timeout: TimeInterval = 3, _ condition: () -> Bool) async {
        let deadline = Date().addingTimeInterval(timeout)
        while !condition(), Date() < deadline {
            try? await Task.sleep(for: .milliseconds(10))
        }
    }

    private func makeService(port: UInt16) -> CloudRealtimeService {
        CloudRealtimeService(proxyBaseURL: { "http://127.0.0.1:\(port)" }, accessToken: { nil }, cachedUsage: { nil })
    }

    private func isReconnecting(_ status: RealtimeConnectionStatus) -> Bool {
        if case .reconnecting = status { return true }
        return false
    }

    // Safety net (passes before NET-1): close routing reaches the service.
    func test_serverClose1001EndsSessionWithoutReconnect() async throws {
        let server = try LocalRealtimeServer(closeAfterReady: 1001)
        let port = try await server.start()
        defer { server.stop() }
        let service = makeService(port: port)
        let seen = Statuses()
        service.onConnectionStatusChanged = { seen.add($0) }
        service.onSegmentBoundary = { seen.add($0) }
        try? await service.connect()
        await waitFor { seen.segments.contains(.endpoint) }
        XCTAssertTrue(seen.segments.contains(.endpoint))
        try await Task.sleep(for: .milliseconds(300))
        XCTAssertFalse(seen.all.contains(where: isReconnecting))
        await service.disconnect()
    }

    func test_twoConnectsOnOneServiceWork() async throws {
        let server = try LocalRealtimeServer()
        let port = try await server.start()
        defer { server.stop() }
        let service = makeService(port: port)
        let seen = Statuses()
        service.onConnectionStatusChanged = { seen.add($0) }
        try await service.connect()
        await service.disconnect()
        try await service.connect()
        await service.disconnect()
        XCTAssertEqual(seen.all.filter { $0 == .connected }.count, 2)
    }

    func test_serviceIsReleasedAfterDisconnect() async throws {
        let server = try LocalRealtimeServer()
        let port = try await server.start()
        defer { server.stop() }
        weak var weakService: CloudRealtimeService?
        do {
            let service = makeService(port: port)
            weakService = service
            try await service.connect()
            await service.disconnect()
        }
        await waitFor { weakService == nil }
        XCTAssertNil(weakService)
    }

    func test_serviceIsReleasedAfterServerClose1001() async throws {
        let server = try LocalRealtimeServer(closeAfterReady: 1001)
        let port = try await server.start()
        defer { server.stop() }
        weak var weakService: CloudRealtimeService?
        do {
            let service = makeService(port: port)
            weakService = service
            let seen = Statuses()
            service.onSegmentBoundary = { seen.add($0) }
            try? await service.connect()
            await waitFor { seen.segments.contains(.endpoint) }
            service.clearCallbacks()
        }
        await waitFor { weakService == nil }
        XCTAssertNil(weakService)
    }

    func test_allInstancesShareOneSession() {
        XCTAssertTrue(CloudRealtimeService().session === CloudRealtimeService().session)
        XCTAssertTrue(CloudRealtimeService().session === RealtimeSocketSession.shared)
    }

    func test_longRunningSessionTimeouts() {
        XCTAssertEqual(LongRunningSessions.upload.configuration.timeoutIntervalForRequest, 1200)
        XCTAssertEqual(LongRunningSessions.job.configuration.timeoutIntervalForRequest, 1200)
        XCTAssertEqual(LongRunningSessions.job.configuration.timeoutIntervalForResource, 7200)
        XCTAssertTrue(AsyncTranscriptionJobService.session(forBodySize: 11 * 1024 * 1024) === LongRunningSessions.job)
        XCTAssertTrue(AsyncTranscriptionJobService.session(forBodySize: 1024) === URLSession.shared)
    }

    func test_elevenLabsSettingsSessionIsReused() {
        XCTAssertTrue(ElevenLabsAccountService.settingsSession === ElevenLabsAccountService.settingsSession)
        XCTAssertEqual(ElevenLabsAccountService.settingsSession.configuration.timeoutIntervalForRequest, 10)
        XCTAssertNil(ElevenLabsAccountService.settingsSession.configuration.httpCookieStorage?.cookies?.first)
    }
}
