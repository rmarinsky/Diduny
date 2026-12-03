import AppKit
import CoreGraphics
import Testing
@testable import Diduny

struct GapSliderTests {
    private let m = GapSliderGeometry.Metrics.regular

    @Test func gapOnBothSidesOfTheHandle() {
        let l = GapSliderGeometry.layout(width: 204, fraction: 0.5, metrics: m)
        #expect(l.handleX == 100)
        #expect(l.handleX - l.activeWidth == 6)
        #expect(l.inactiveStart - (l.handleX + 4) == 6)
        #expect(l.inactiveStart + l.inactiveWidth == 204)
    }

    @Test func handleStaysInsideAtTheEnds() {
        let start = GapSliderGeometry.layout(width: 204, fraction: 0, metrics: m)
        #expect(start.handleX == 0 && start.activeWidth == 0)
        let end = GapSliderGeometry.layout(width: 204, fraction: 1, metrics: m)
        #expect(end.handleX == 200 && end.inactiveWidth == 0)
    }

    @Test func pointerPositionMapsToFraction() {
        #expect(GapSliderGeometry.fraction(at: 102, width: 204, metrics: m) == 0.5)
        #expect(GapSliderGeometry.fraction(at: -20, width: 204, metrics: m) == 0)
        #expect(GapSliderGeometry.fraction(at: 400, width: 204, metrics: m) == 1)
    }

    /// The main window moves by its background; the slider's drag view must not let it.
    @MainActor @Test func dragMovesTheHandleNotTheWindow() throws {
        let surface = GapSliderDragSurface.Surface(frame: NSRect(x: 0, y: 0, width: 204, height: 44))
        var xs: [CGFloat] = []
        var ended = 0
        surface.onChanged = { xs.append($0) }
        surface.onEnded = { ended += 1 }
        func event(_ type: NSEvent.EventType, x: CGFloat) throws -> NSEvent {
            try #require(NSEvent.mouseEvent(
                with: type, location: NSPoint(x: x, y: 20), modifierFlags: [], timestamp: 0,
                windowNumber: 0, context: nil, eventNumber: 0, clickCount: 1, pressure: 1
            ))
        }

        #expect(!surface.mouseDownCanMoveWindow)
        surface.mouseDown(with: try event(.leftMouseDown, x: 50))
        surface.mouseDragged(with: try event(.leftMouseDragged, x: 102))
        surface.mouseUp(with: try event(.leftMouseUp, x: 102))
        #expect(xs == [50, 102])
        #expect(ended == 1)
    }
}
