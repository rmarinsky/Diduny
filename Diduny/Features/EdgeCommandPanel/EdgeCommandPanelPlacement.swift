import AppKit

enum EdgeCommandPanelDockEdge: String, Equatable {
    case left
    case right
    case top
    case bottom
}

struct EdgeCommandPanelDock: Equatable {
    let edge: EdgeCommandPanelDockEdge
    let offset: CGFloat

    init(edge: EdgeCommandPanelDockEdge, offset: CGFloat) {
        self.edge = edge
        self.offset = offset
    }

    /// Restores a dock persisted as raw values; nil when either value is
    /// missing or the edge name is unknown. A stale offset from a
    /// disconnected screen is safe — placement clamps it to the visible frame.
    init?(rawEdge: String?, offset: Double?) {
        guard let rawEdge, let edge = EdgeCommandPanelDockEdge(rawValue: rawEdge), let offset else {
            return nil
        }
        self.init(edge: edge, offset: CGFloat(offset))
    }
}

enum EdgeCommandPanelPlacement {
    static let expandedCornerRadius: CGFloat = 12
    static let liveControlHitTargetHeight: CGFloat = 38
    static let meetingSuggestionControlHitTargetHeight: CGFloat = 38
    /// Design-spec 3.3: one width in every expanded state.
    static let panelWidth: CGFloat = DS.Panel.width

    /// - Parameter excluding: edges shared with another display; the pointer passes through them, so a tab there
    ///   could not be revealed.
    static func nearestDock(
        to proposedFrame: NSRect,
        in visibleFrame: NSRect,
        excluding: Set<EdgeCommandPanelDockEdge> = []
    ) -> EdgeCommandPanelDock {
        let distances: [(EdgeCommandPanelDockEdge, CGFloat)] = [
            (.left, abs(proposedFrame.minX - visibleFrame.minX)),
            (.right, abs(visibleFrame.maxX - proposedFrame.maxX)),
            (.bottom, abs(proposedFrame.minY - visibleFrame.minY)),
            (.top, abs(visibleFrame.maxY - proposedFrame.maxY))
        ].filter { !excluding.contains($0.0) }
        let edge = distances.min(by: { $0.1 < $1.1 })?.0 ?? .top
        let offset = edge == .left || edge == .right ? proposedFrame.midY : proposedFrame.midX
        return EdgeCommandPanelDock(edge: edge, offset: offset)
    }

    static func frame(
        in visibleFrame: NSRect,
        dock: EdgeCommandPanelDock,
        presentation: EdgeCommandPanelPresentation,
        contentHeight: CGFloat? = nil
    ) -> NSRect {
        let size = size(for: presentation, edge: dock.edge, contentHeight: contentHeight)
        let origin = switch dock.edge {
        case .left:
            NSPoint(
                x: visibleFrame.minX,
                y: clampedOrigin(
                    dock.offset,
                    length: size.height,
                    minimum: visibleFrame.minY,
                    maximum: visibleFrame.maxY
                )
            )
        case .right:
            NSPoint(
                x: visibleFrame.maxX - size.width,
                y: clampedOrigin(
                    dock.offset,
                    length: size.height,
                    minimum: visibleFrame.minY,
                    maximum: visibleFrame.maxY
                )
            )
        case .top:
            NSPoint(
                x: clampedOrigin(
                    dock.offset,
                    length: size.width,
                    minimum: visibleFrame.minX,
                    maximum: visibleFrame.maxX
                ),
                y: visibleFrame.maxY - size.height
            )
        case .bottom:
            NSPoint(
                x: clampedOrigin(
                    dock.offset,
                    length: size.width,
                    minimum: visibleFrame.minX,
                    maximum: visibleFrame.maxX
                ),
                y: visibleFrame.minY
            )
        }

        return NSRect(origin: origin, size: size)
    }

    static func size(
        for presentation: EdgeCommandPanelPresentation,
        edge: EdgeCommandPanelDockEdge,
        contentHeight: CGFloat? = nil
    ) -> NSSize {
        guard presentation != .collapsed else { return collapsedSize(for: edge) }
        return NSSize(width: panelWidth, height: contentHeight ?? fallbackHeight(for: presentation))
    }

    /// Used until the content reports its fitting height (live panels fill the window today).
    private static func fallbackHeight(for presentation: EdgeCommandPanelPresentation) -> CGFloat {
        switch presentation {
        case .collapsed: 0
        case let .commands(isCloud): isCloud ? 326 : 250
        // Design-spec 10.3: dictation 311.7, meeting 417 (two captioned segment groups), Translate meeting 362, meeting prompt 229.
        case let .live(mode):
            switch mode {
            case .meetingTranslation: 362
            case _ where mode.isMeeting: 417
            default: 312
            }
        case .meetingSuggestion: 229
        }
    }

    static let expandedSize = NSSize(width: panelWidth, height: 326)

    private static func collapsedSize(for edge: EdgeCommandPanelDockEdge) -> NSSize {
        switch edge {
        case .left, .right: NSSize(width: 14, height: 64)
        case .top, .bottom: NSSize(width: 64, height: 14)
        }
    }

    private static func clampedOrigin(_ offset: CGFloat, length: CGFloat, minimum: CGFloat,
                                      maximum: CGFloat) -> CGFloat
    {
        min(max(offset - length / 2, minimum), maximum - length)
    }

    /// The default dock: top edge, centered under the camera of a notched display (between the two menu bar
    /// areas beside the notch), else the top center of the display.
    static func defaultDock(
        screenFrame: NSRect,
        auxiliaryTopLeftArea: NSRect?,
        auxiliaryTopRightArea: NSRect?
    ) -> EdgeCommandPanelDock {
        guard let left = auxiliaryTopLeftArea, let right = auxiliaryTopRightArea else {
            return EdgeCommandPanelDock(edge: .top, offset: screenFrame.midX)
        }
        return EdgeCommandPanelDock(edge: .top, offset: (left.maxX + right.minX) / 2)
    }

    /// The tab's frame pushed out past its edge: where it slides out from and back to.
    static func retractedFrame(_ frame: NSRect, edge: EdgeCommandPanelDockEdge) -> NSRect {
        switch edge {
        case .left: frame.offsetBy(dx: -frame.width, dy: 0)
        case .right: frame.offsetBy(dx: frame.width, dy: 0)
        case .top: frame.offsetBy(dx: 0, dy: frame.height)
        case .bottom: frame.offsetBy(dx: 0, dy: -frame.height)
        }
    }

    /// Edges of a display that touch another display: the pointer crosses them to the other display.
    static func sharedEdges(
        of screenFrame: NSRect,
        among otherScreenFrames: [NSRect]
    ) -> Set<EdgeCommandPanelDockEdge> {
        var edges = Set<EdgeCommandPanelDockEdge>()
        for other in otherScreenFrames where other != screenFrame {
            let overlapsVertically = other.minY < screenFrame.maxY && other.maxY > screenFrame.minY
            let overlapsHorizontally = other.minX < screenFrame.maxX && other.maxX > screenFrame.minX
            if overlapsVertically, other.maxX == screenFrame.minX { edges.insert(.left) }
            if overlapsVertically, other.minX == screenFrame.maxX { edges.insert(.right) }
            if overlapsHorizontally, other.minY == screenFrame.maxY { edges.insert(.top) }
            if overlapsHorizontally, other.maxY == screenFrame.minY { edges.insert(.bottom) }
        }
        return edges
    }

    /// Whether a pointer location counts as touching the given screen edge — the hot zone is the whole edge
    /// of that display (same idea as the Dock). An edge shared with another display never counts.
    static func edgeHotZoneContains(
        _ location: NSPoint,
        screenFrame: NSRect,
        edge: EdgeCommandPanelDockEdge,
        sharedEdges: Set<EdgeCommandPanelDockEdge> = [],
        threshold: CGFloat = 2
    ) -> Bool {
        guard !sharedEdges.contains(edge), NSMouseInRect(location, screenFrame, false) else { return false }
        return switch edge {
        case .left: location.x <= screenFrame.minX + threshold
        case .right: location.x >= screenFrame.maxX - threshold
        case .top: location.y >= screenFrame.maxY - threshold
        case .bottom: location.y <= screenFrame.minY + threshold
        }
    }
}

/// The hot zones of a hidden tab, worked out once when it hides (IDLE-4 plan B): the mouse-move handler
/// first asks this cheap check, so a move far from the edge does no screen search.
struct EdgeRevealZones: Equatable {
    struct Zone: Equatable {
        let screenFrame: NSRect
        let sharedEdges: Set<EdgeCommandPanelDockEdge>
    }

    let edge: EdgeCommandPanelDockEdge
    let zones: [Zone]

    /// Whether the move can matter: the pointer is in a hot zone, or a dwell already started (the move
    /// that leaves the zone must still reach the dwell to reset it).
    func shouldTrack(_ location: NSPoint, dwellStarted: Bool) -> Bool {
        dwellStarted || zones.contains { zone in
            EdgeCommandPanelPlacement.edgeHotZoneContains(
                location, screenFrame: zone.screenFrame, edge: edge, sharedEdges: zone.sharedEdges
            )
        }
    }
}

enum EdgeCommandPanelHoverPolicy {
    /// - Parameter openSurfaceFrame: an open picker menu or popup; the panel never collapses under it (ADR-0012 D7).
    static func shouldCollapse(
        pointer: NSPoint,
        panelFrame: NSRect,
        isDragging: Bool,
        openSurfaceFrame: NSRect? = nil
    ) -> Bool {
        openSurfaceFrame == nil && !isDragging && !panelFrame.contains(pointer)
    }

    /// A picker menu or popup just closed. No hover-exit event follows if the pointer already left the panel
    /// while the surface was open, so the expanded panel re-runs the collapse when the pointer is outside.
    static func shouldCollapseAfterSurfaceClose(
        pointer: NSPoint,
        panelFrame: NSRect,
        isExpanded: Bool,
        isDragging: Bool
    ) -> Bool {
        isExpanded && shouldCollapse(pointer: pointer, panelFrame: panelFrame, isDragging: isDragging)
    }
}

/// The collapsed edge tab auto-hides after a few idle seconds (it annoys
/// people when it sits on the screen edge permanently). It must never hide
/// under the pointer, mid-drag, or while the expanded live modal is open.
/// A minimized live-recording tab (red dot) does auto-hide, then reappears
/// on edge hover until the user clicks to restore the modal.
enum EdgeCommandPanelAutoHidePolicy {
    static let delay: TimeInterval = 3

    static func shouldHide(
        pointer: NSPoint,
        panelFrame: NSRect,
        isDragging: Bool,
        isExpanded: Bool,
        isShowingLiveFeedback: Bool,
        isLiveFeedbackMinimized: Bool = false,
        openSurfaceFrame: NSRect? = nil,
        isPointerInEdgeZone: Bool = false
    ) -> Bool {
        let liveModalExpanded = isShowingLiveFeedback && !isLiveFeedbackMinimized
        return openSurfaceFrame == nil
            && !isPointerInEdgeZone
            && !isDragging
            && !isExpanded
            && !liveModalExpanded
            && !panelFrame.contains(pointer)
    }

    /// Auto-hide may run for idle tabs and for minimized live tabs.
    static func shouldSchedule(isLiveFeedbackMinimized _: Bool) -> Bool {
        true
    }
}

/// Two steps on every edge: the pointer rests on the docked edge → the hidden tab slides out; the pointer
/// then goes onto the tab → the panel opens.
enum EdgeCommandPanelRevealPolicy {
    static let normalDwell: TimeInterval = 0.15
    /// A full-screen app shows its menu bar from the top edge, so the tab waits longer there.
    static let fullScreenDwell: TimeInterval = 0.3
    /// The revealed tab goes back after the pointer leaves the tab and the edge.
    static let retreatDelay: TimeInterval = 0.45

    /// The menu bar is hidden on the display (a full-screen app, or a menu bar that hides itself).
    static func dwell(screenFrame: NSRect, visibleFrame: NSRect) -> TimeInterval {
        visibleFrame.maxY >= screenFrame.maxY ? fullScreenDwell : normalDwell
    }
}

/// Time the pointer has rested in the edge hot zone. A held mouse button (a window drag, a text selection)
/// or leaving the zone starts it again.
struct EdgeRevealDwell {
    private(set) var startedAt: TimeInterval?

    /// - Returns: true when a new dwell starts (the caller arms a timer).
    mutating func track(isInZone: Bool, isMouseButtonHeld: Bool, now: TimeInterval) -> Bool {
        guard isInZone, !isMouseButtonHeld else {
            startedAt = nil
            return false
        }
        guard startedAt == nil else { return false }
        startedAt = now
        return true
    }

    func isDue(now: TimeInterval, delay: TimeInterval) -> Bool {
        guard let startedAt else { return false }
        return now - startedAt >= delay
    }
}

/// This update moves everyone's tab to the top-center default once; later drags are kept.
enum EdgeCommandPanelDockMigration {
    static func runIfNeeded(_ settings: SettingsStorage) {
        guard !settings.edgePanelDockMovedToTopCenter else { return }
        settings.edgePanelDockEdge = nil
        settings.edgePanelDockOffset = nil
        settings.edgePanelDockMovedToTopCenter = true
    }
}

enum EdgeCommandPanelMinimizedLivePolicy {
    /// Hover may open the command menu only when live recording is not minimized.
    static func shouldAllowHoverExpand(isLiveFeedbackMinimized: Bool) -> Bool {
        !isLiveFeedbackMinimized
    }
}

/// How the live panel comes on screen. Only a click on the minimized tab morphs: at a recording's start
/// the main thread may be held by the microphone, and an animation would freeze half way.
enum EdgeCommandPanelLiveEntrance: Equatable {
    case update, morph, immediate

    static func make(alreadyLive: Bool, restoredByUser: Bool) -> Self {
        if alreadyLive { return .update }
        return restoredByUser ? .morph : .immediate
    }
}
