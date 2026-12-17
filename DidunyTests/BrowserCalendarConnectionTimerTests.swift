@testable import Diduny
import Foundation
import Testing

/// IDLE-9: the browser-calendar timer runs only while reading is on and a window is connected.
@MainActor
@Suite(.serialized)
struct BrowserCalendarConnectionTimerTests {
    private func folder() -> URL {
        FileManager.default.temporaryDirectory.appendingPathComponent("BrowserCalendarTimer-\(UUID().uuidString)")
    }

    // Safety net (today's API).
    @Test func notConnectedReadDoesNothing() {
        let isolated = IsolatedSettings("BrowserCalendarTimer")
        let connection = BrowserCalendarConnection(directory: folder(), settings: isolated.settings)
        defer { connection.stop() }
        #expect(connection.connected == false)
        connection.read(force: true)
        #expect(connection.busy == false)
        #expect(connection.lastAttempt == nil)
    }
}
