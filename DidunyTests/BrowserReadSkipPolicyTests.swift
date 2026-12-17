@testable import Diduny
import Foundation
import Testing

/// CAL-4: background reads skip the walk only after 3 equal full reads, and at most for 5 minutes.
struct BrowserReadSkipPolicyTests {
    private let probe = BrowserReadSkipPolicy.Probe(title: "Diduny Calendar · x", url: URL(string: "https://calendar.google.com/calendar/r/week/2026/10/12")!)

    private func stable(at now: TimeInterval) -> BrowserReadSkipPolicy {
        var policy = BrowserReadSkipPolicy()
        for step in 0..<3 { policy.recordFullRead(probe: probe, eventsChanged: step == 0, now: now - TimeInterval(120 - step * 60)) }
        return policy
    }

    @Test func skipsAfterThreeEqualReads() {
        let policy = stable(at: 1000)
        #expect(policy.sameFullReads == 3)
        #expect(policy.shouldSkip(probe: probe, frontmost: false, forced: false, now: 1000))
    }

    @Test func neverSkipsWhenForcedFrontmostOrAnotherPage() {
        let policy = stable(at: 1000)
        #expect(!policy.shouldSkip(probe: probe, frontmost: false, forced: true, now: 1000))
        #expect(!policy.shouldSkip(probe: probe, frontmost: true, forced: false, now: 1000))
        let other = BrowserReadSkipPolicy.Probe(title: probe.title, url: URL(string: "https://calendar.google.com/calendar/r/week/2026/10/19")!)
        #expect(!policy.shouldSkip(probe: other, frontmost: false, forced: false, now: 1000))
        let renamed = BrowserReadSkipPolicy.Probe(title: "Other", url: probe.url)
        #expect(!policy.shouldSkip(probe: renamed, frontmost: false, forced: false, now: 1000))
    }

    @Test func fewerThanThreeEqualReadsDoNotSkip() {
        var policy = BrowserReadSkipPolicy()
        policy.recordFullRead(probe: probe, eventsChanged: true, now: 0)
        policy.recordFullRead(probe: probe, eventsChanged: false, now: 60)
        #expect(policy.sameFullReads == 2)
        #expect(!policy.shouldSkip(probe: probe, frontmost: false, forced: false, now: 120))
    }

    @Test func aFullReadAtLeastFiveMinutesOldIsDue() {
        let policy = stable(at: 1000)
        let last = policy.lastFullRead ?? 0
        #expect(policy.shouldSkip(probe: probe, frontmost: false, forced: false, now: last + 299))
        #expect(!policy.shouldSkip(probe: probe, frontmost: false, forced: false, now: last + 300))
    }

    @Test func changedEventsStartTheCountAgain() {
        var policy = stable(at: 1000)
        policy.recordFullRead(probe: probe, eventsChanged: true, now: 1100)
        #expect(policy.sameFullReads == 1)
        #expect(!policy.shouldSkip(probe: probe, frontmost: false, forced: false, now: 1110))
    }
}
