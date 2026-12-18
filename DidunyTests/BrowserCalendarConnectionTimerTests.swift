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

    @Test func policy() {
        #expect(BrowserCalendarTimerPolicy.interval(enabled: false, connected: true, successes: 3) == nil)
        #expect(BrowserCalendarTimerPolicy.interval(enabled: true, connected: false, successes: 0) == nil)
        #expect(BrowserCalendarTimerPolicy.interval(enabled: true, connected: true, successes: 0) == 2)
        #expect(BrowserCalendarTimerPolicy.interval(enabled: true, connected: true, successes: 3) == 15)
    }

    @Test func noTimerWithoutAConnection() {
        let isolated = IsolatedSettings("BrowserCalendarTimer")
        let connection = BrowserCalendarConnection(directory: folder(), settings: isolated.settings)
        defer { connection.stop() }
        #expect(connection.timerInterval == nil)
        connection.setEnabled(true)
        #expect(connection.timerInterval == nil, "on, but no window connected")
        connection.disconnect()
        #expect(connection.timerInterval == nil)
        connection.setEnabled(false)
        #expect(connection.timerInterval == nil)
    }
}
