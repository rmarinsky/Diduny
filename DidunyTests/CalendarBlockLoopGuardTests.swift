@testable import Diduny
import XCTest

/// CAL-2 §5: the loop guard pauses store-triggered Busy block passes that keep writing.
final class CalendarBlockLoopGuardTests: XCTestCase {
    private let t0 = Date(timeIntervalSince1970: 1_800_000_000)

    func testPausesExactlyOnceAtTheFifthWritingPassIn300s() {
        var guardState = CalendarBlockLoopGuard()
        var turnedOn: [Int] = []
        for index in 0 ..< 8 where guardState.record(applied: 1, at: t0.addingTimeInterval(Double(index) * 10)) {
            turnedOn.append(index)
        }
        XCTAssertEqual(turnedOn, [4])
        XCTAssertFalse(guardState.allowsStoreTriggeredPass(now: t0.addingTimeInterval(100)))
    }

    func testPassesThatWroteNothingNeverCount() {
        var guardState = CalendarBlockLoopGuard()
        for index in 0 ..< 20 {
            XCTAssertFalse(guardState.record(applied: 0, at: t0.addingTimeInterval(Double(index))))
        }
        XCTAssertTrue(guardState.writingPasses.isEmpty)
        XCTAssertTrue(guardState.allowsStoreTriggeredPass(now: t0.addingTimeInterval(20)))
    }

    func testWritingPassesOlderThan300sDrop() {
        var guardState = CalendarBlockLoopGuard()
        for index in 0 ..< 4 { XCTAssertFalse(guardState.record(applied: 2, at: t0.addingTimeInterval(Double(index)))) }
        // The first four are more than 300 s old now: this is the first of a new run, not the fifth.
        XCTAssertFalse(guardState.record(applied: 1, at: t0.addingTimeInterval(400)))
        XCTAssertEqual(guardState.writingPasses.count, 1)
        XCTAssertTrue(guardState.allowsStoreTriggeredPass(now: t0.addingTimeInterval(400)))
    }

    func testPauseEndsAfter1800s() {
        var guardState = CalendarBlockLoopGuard()
        for index in 0 ..< 5 { _ = guardState.record(applied: 1, at: t0.addingTimeInterval(Double(index))) }
        let pausedAt = t0.addingTimeInterval(4)
        XCTAssertEqual(guardState.pausedUntil, pausedAt.addingTimeInterval(1800))
        XCTAssertFalse(guardState.allowsStoreTriggeredPass(now: pausedAt.addingTimeInterval(1799)))
        XCTAssertTrue(guardState.allowsStoreTriggeredPass(now: pausedAt.addingTimeInterval(1800)))
    }

    func testWritingWhilePausedDoesNotExtendThePause() {
        var guardState = CalendarBlockLoopGuard()
        for index in 0 ..< 5 { _ = guardState.record(applied: 1, at: t0.addingTimeInterval(Double(index))) }
        let until = guardState.pausedUntil
        for index in 0 ..< 10 { XCTAssertFalse(guardState.record(applied: 1, at: t0.addingTimeInterval(100 + Double(index)))) }
        XCTAssertEqual(guardState.pausedUntil, until)
    }
}
