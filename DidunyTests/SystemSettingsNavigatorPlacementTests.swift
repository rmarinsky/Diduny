import CoreGraphics
@testable import Diduny
import Testing

struct SystemSettingsNavigatorPlacementTests {
    private let screen = CGRect(x: 0, y: 0, width: 1512, height: 944)
    private let panelSize = CGSize(width: 282, height: 120)

    @Test("Quartz top-left rect converts to AppKit bottom-left coordinates")
    func quartzToAppKitConversion() {
        let quartz = CGRect(x: 200, y: 100, width: 700, height: 600)
        let appKit = SystemSettingsWindowTracker.appKitRect(fromQuartz: quartz, primaryScreenHeight: 982)
        #expect(appKit == CGRect(x: 200, y: 282, width: 700, height: 600))
    }

    @Test("Places navigator to the right of System Settings with a left-pointing arrow when space allows")
    func placesOnRightByDefault() {
        let settings = CGRect(x: 200, y: 180, width: 715, height: 620)
        let result = SystemSettingsWindowTracker.placement(
            settingsFrame: settings,
            panelSize: panelSize,
            visibleFrame: screen
        )
        #expect(result.arrowEdge == .left)
        #expect(result.origin.x == settings.maxX + SystemSettingsWindowTracker.gap)
        let expectedY = settings.maxY - settings.height * SystemSettingsWindowTracker.verticalAnchorFraction - panelSize.height / 2
        #expect(abs(result.origin.y - expectedY) < 0.5)
    }

    @Test("Flips to the left side with a right-pointing arrow when System Settings sits near the right edge")
    func flipsToLeftWhenRightEdgeTight() {
        let settings = CGRect(x: 780, y: 180, width: 715, height: 620)
        let result = SystemSettingsWindowTracker.placement(
            settingsFrame: settings,
            panelSize: panelSize,
            visibleFrame: screen
        )
        #expect(result.arrowEdge == .right)
        #expect(result.origin.x == settings.minX - SystemSettingsWindowTracker.gap - panelSize.width)
    }

    @Test("Falls back inside the top-right visible frame with no arrow when System Settings fills the display")
    func fallsBackInsideWhenFullWidth() {
        let settings = CGRect(x: 0, y: 0, width: 1512, height: 944)
        let result = SystemSettingsWindowTracker.placement(
            settingsFrame: settings,
            panelSize: panelSize,
            visibleFrame: screen
        )
        #expect(result.arrowEdge == .none)
        #expect(result.origin.x == screen.maxX - SystemSettingsWindowTracker.screenMargin - panelSize.width)
        #expect(result.origin.y == screen.maxY - SystemSettingsWindowTracker.screenMargin - panelSize.height)
    }
}
