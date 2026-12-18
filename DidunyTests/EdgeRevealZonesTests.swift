import AppKit
@testable import Diduny
import Testing

/// IDLE-4 plan B: the cheap check in front of the mouse-move handler skips only the moves the old path
/// ignored (outside every hot zone, with no dwell running).
struct EdgeRevealZonesTests {
    private let main = NSRect(x: 0, y: 0, width: 1512, height: 982)
    private let external = NSRect(x: 1512, y: 0, width: 2560, height: 1440)

    /// The old handler: the screen under the pointer (or the hidden one), then the hot zone of that screen.
    private func oldPathCounts(_ point: NSPoint, edge: EdgeCommandPanelDockEdge, screens: [NSRect]) -> Bool {
        guard let screen = screens.first(where: { NSMouseInRect(point, $0, false) }) else { return false }
        return EdgeCommandPanelPlacement.edgeHotZoneContains(
            point, screenFrame: screen, edge: edge,
            sharedEdges: EdgeCommandPanelPlacement.sharedEdges(of: screen, among: screens)
        )
    }

    private func zones(_ edge: EdgeCommandPanelDockEdge, _ screens: [NSRect]) -> EdgeRevealZones {
        EdgeRevealZones(edge: edge, zones: screens.map {
            .init(screenFrame: $0, sharedEdges: EdgeCommandPanelPlacement.sharedEdges(of: $0, among: screens))
        })
    }

    @Test("The check agrees with the old path at every sampled point, on every edge", arguments: [
        EdgeCommandPanelDockEdge.top, .bottom, .left, .right
    ])
    func agreesWithOldPath(edge: EdgeCommandPanelDockEdge) {
        let screens = [main, external]
        let check = zones(edge, screens)
        var points: [NSPoint] = []
        for x in stride(from: -2.0, through: 4074, by: 37) {
            for y in [-1.0, 0, 1, 2, 3, 500, 979, 980, 981, 982, 1437, 1438, 1439, 1440] { points.append(NSPoint(x: x, y: y)) }
        }
        for y in stride(from: -2.0, through: 1442, by: 29) {
            for x in [-1.0, 0, 1, 2, 3, 1509, 1510, 1511, 1512, 1513, 4069, 4070, 4071, 4072] { points.append(NSPoint(x: x, y: y)) }
        }
        for point in points {
            #expect(check.shouldTrack(point, dwellStarted: false) == oldPathCounts(point, edge: edge, screens: screens),
                    "\(point)")
        }
    }

    @Test("A running dwell always gets the move, so leaving the zone resets it")
    func dwellGetsEveryMove() {
        let check = zones(.top, [main])
        #expect(!check.shouldTrack(NSPoint(x: 700, y: 400), dwellStarted: false))
        #expect(check.shouldTrack(NSPoint(x: 700, y: 400), dwellStarted: true))
    }

    @Test("An edge shared with another display gives no zone")
    func sharedEdgeHasNoZone() {
        let check = zones(.right, [main, external])
        #expect(!check.shouldTrack(NSPoint(x: 1511, y: 500), dwellStarted: false))
        #expect(check.shouldTrack(NSPoint(x: 4071, y: 500), dwellStarted: false))
    }
}
