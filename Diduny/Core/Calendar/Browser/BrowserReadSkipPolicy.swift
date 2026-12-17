import Foundation

/// When a background read may skip the page walk (CAL-4, D-24): after 3 equal full reads in a row of the same
/// page (title and URL), with the browser in the background, full reads come every 5 minutes. A forced read
/// (wake, launch, switching on), the browser in front, another title or URL, or a full read that found other
/// events always walk.
struct BrowserReadSkipPolicy: Sendable {
    static let maxSkipAge: TimeInterval = 300
    static let stableReads = 3

    struct Probe: Equatable, Sendable {
        let title: String
        let url: URL
    }

    private(set) var lastProbe: Probe?
    private(set) var sameFullReads = 0
    /// `systemUptime` of the last full read.
    private(set) var lastFullRead: TimeInterval?

    func shouldSkip(probe: Probe, frontmost: Bool, forced: Bool, now: TimeInterval) -> Bool {
        guard !forced, !frontmost, probe == lastProbe, sameFullReads >= Self.stableReads,
              let last = lastFullRead, now - last < Self.maxSkipAge else { return false }
        return true
    }

    mutating func recordFullRead(probe: Probe, eventsChanged: Bool, now: TimeInterval) {
        sameFullReads = (probe == lastProbe && !eventsChanged) ? sameFullReads + 1 : 1
        lastProbe = probe
        lastFullRead = now
    }
}
