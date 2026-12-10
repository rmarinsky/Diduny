import AppKit
import CoreGraphics
import Foundation

/// Side of the navigator callout where the directional arrow points toward System Settings.
enum PermissionNavigatorArrowEdge: Equatable, Sendable {
    case left
    case right
    case none
}

/// Result of anchoring the navigator next to the System Settings window in AppKit screen coordinates.
struct PermissionNavigatorPlacement: Equatable, Sendable {
    let origin: CGPoint
    let arrowEdge: PermissionNavigatorArrowEdge
}

/// Locates the macOS System Settings window via `CGWindowListCopyWindowInfo` (no Accessibility or
/// Screen Recording permission required) and computes the anchored frame for the Permission Navigator.
enum SystemSettingsWindowTracker {
    static let systemSettingsBundleID = "com.apple.systempreferences"
    static let gap: CGFloat = 10
    static let screenMargin: CGFloat = 16
    static let minWindowSide: CGFloat = 300
    /// Vertical anchor fraction down from the top edge of System Settings (the toggle list zone).
    static let verticalAnchorFraction: CGFloat = 0.46

    /// Converts a Quartz window rect (origin top-left of primary screen, y down) to AppKit screen
    /// coordinates (origin bottom-left of primary screen, y up).
    static func appKitRect(fromQuartz quartzRect: CGRect, primaryScreenHeight: CGFloat) -> CGRect {
        let appKitY = primaryScreenHeight - quartzRect.origin.y - quartzRect.height
        return CGRect(x: quartzRect.origin.x, y: appKitY, width: quartzRect.width, height: quartzRect.height)
    }

    /// Returns the largest on-screen normal-layer window belonging to System Settings, in AppKit coordinates.
    @MainActor
    static func currentSettingsFrame() -> CGRect? {
        guard let app = NSRunningApplication
            .runningApplications(withBundleIdentifier: systemSettingsBundleID)
            .first,
              let windowList = CGWindowListCopyWindowInfo(
                  [.optionOnScreenOnly, .excludeDesktopElements],
                  kCGNullWindowID
              ) as? [[String: Any]],
              let primaryHeight = NSScreen.screens.first?.frame.height
        else { return nil }

        let pid = app.processIdentifier
        let candidates: [CGRect] = windowList.compactMap { entry in
            guard (entry[kCGWindowOwnerPID as String] as? pid_t) == pid,
                  (entry[kCGWindowLayer as String] as? Int) == 0,
                  let boundsDict = entry[kCGWindowBounds as String] as? NSDictionary,
                  let cgRect = CGRect(dictionaryRepresentation: boundsDict),
                  cgRect.width >= minWindowSide,
                  cgRect.height >= minWindowSide
            else { return nil }
            return appKitRect(fromQuartz: cgRect, primaryScreenHeight: primaryHeight)
        }

        return candidates.max(by: { $0.width * $0.height < $1.width * $1.height })
    }

    /// Pure placement math in AppKit coordinates (y up). Prefers the right edge of System Settings,
    /// falls back to the left edge, and finally docks inside the top-right corner of `visibleFrame`
    /// when System Settings fills the display.
    static func placement(
        settingsFrame: CGRect,
        panelSize: CGSize,
        visibleFrame: CGRect
    ) -> PermissionNavigatorPlacement {
        let inner = visibleFrame.insetBy(dx: screenMargin, dy: screenMargin)
        let targetMidY = settingsFrame.maxY - settingsFrame.height * verticalAnchorFraction
        let unclampedY = targetMidY - panelSize.height / 2
        let y = min(max(unclampedY, inner.minY), max(inner.minY, inner.maxY - panelSize.height))

        let rightX = settingsFrame.maxX + gap
        if rightX + panelSize.width <= inner.maxX {
            return PermissionNavigatorPlacement(
                origin: CGPoint(x: rightX, y: y),
                arrowEdge: .left
            )
        }

        let leftX = settingsFrame.minX - gap - panelSize.width
        if leftX >= inner.minX {
            return PermissionNavigatorPlacement(
                origin: CGPoint(x: leftX, y: y),
                arrowEdge: .right
            )
        }

        return PermissionNavigatorPlacement(
            origin: CGPoint(
                x: max(inner.minX, inner.maxX - panelSize.width),
                y: max(inner.minY, inner.maxY - panelSize.height)
            ),
            arrowEdge: .none
        )
    }

    /// Picks the screen containing the center of `settingsFrame`, falling back to `NSScreen.main`.
    @MainActor
    static func visibleFrame(for settingsFrame: CGRect) -> CGRect {
        let center = CGPoint(x: settingsFrame.midX, y: settingsFrame.midY)
        if let screen = NSScreen.screens.first(where: { $0.frame.contains(center) }) {
            return screen.visibleFrame
        }
        return (NSScreen.main ?? NSScreen.screens.first)?.visibleFrame ?? settingsFrame
    }
}
