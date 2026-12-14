import AppKit
import QuartzCore

extension EdgeCommandPanelController {
    func position(
        _ panel: NSPanel,
        presentation: EdgeCommandPanelPresentation,
        on explicitVisibleFrame: NSRect? = nil,
        morphFromTab: Bool = false
    ) {
        // A live drag owns the frame; phase changes and toasts must not snap
        // the panel back to its dock mid-drag. onDragEnd re-docks and calls
        // position() again after clearing the drag offset.
        guard dragCursorOffset == nil else { return }
        let (resolvedDock, screen) = resolveDock(for: panel)
        let visibleFrame = explicitVisibleFrame
            ?? screen?.visibleFrame
            ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        dock = resolvedDock
        model?.dockEdge = resolvedDock.edge
        let isExpanded = presentation != .collapsed
        model?.isExpanded = isExpanded
        panelContentView?.setExpanded(isExpanded, animated: morphFromTab || (panel.isVisible && panel.alphaValue > 0))
        // Backstop clip: the SwiftUI material's shape mask can be lost by the
        // window server; the layer clip keeps expanded corners rounded no
        // matter what. The collapsed tab keeps its own edge-flush shape.
        panelContentView?.applyCornerMask(
            isExpanded ? EdgeCommandPanelPlacement.expandedCornerRadius : 0
        )

        let frame = EdgeCommandPanelPlacement.frame(
            in: visibleFrame,
            dock: resolvedDock,
            presentation: presentation,
            contentHeight: fittingHeight(for: presentation, maximum: visibleFrame.height)
        )
        let motion = MotionPreference.current
        if morphFromTab {
            let tabFrame = EdgeCommandPanelPlacement.frame(
                in: visibleFrame,
                dock: resolvedDock,
                presentation: .collapsed
            )
            morphPanel(panel, from: tabFrame, to: frame)
        } else if panel.isVisible, isExpanded {
            // M2: height follows the content swap; the docked edge stays fixed (placement).
            let height = MotionPolicy.heightChange(preference: motion)
            guard height.animated else {
                panel.setFrame(frame, display: true)
                return
            }
            let points = height.controlPoints
            NSAnimationContext.runAnimationGroup { context in
                context.duration = height.duration
                context.timingFunction = CAMediaTimingFunction(
                    controlPoints: points[0], points[1], points[2], points[3]
                )
                panel.animator().setFrame(frame, display: true)
            }
        } else if panel.isVisible {
            NSAnimationContext.runAnimationGroup { context in
                context.duration = 0.24
                context.timingFunction = CAMediaTimingFunction(controlPoints: 0.32, 0.72, 0, 1)
                panel.animator().setFrame(frame, display: true)
            }
        } else {
            panel.setFrame(frame, display: true)
        }
    }

    /// A recording's start: the whole panel, drawn before this returns. The microphone starts on the main
    /// thread right after this, and a stuck device holds that thread for 10 s; a morph would freeze there as
    /// an empty skeleton or a half-transparent window.
    func presentLiveImmediately(
        _ panel: NSPanel,
        presentation: EdgeCommandPanelPresentation,
        entrance: EdgeCommandPanelLiveEntrance = .immediate
    ) {
        guard dragCursorOffset == nil else { return }
        let (resolvedDock, screen) = resolveDock(for: panel)
        let visibleFrame = screen?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        dock = resolvedDock
        model?.dockEdge = resolvedDock.edge
        model?.isExpanded = true
        DictationOverlayController.shared.store.contentRevealed = true
        panelContentView?.setExpanded(true, animated: false)
        panelContentView?.applyCornerMask(EdgeCommandPanelPlacement.expandedCornerRadius)
        panel.setFrame(
            EdgeCommandPanelPlacement.frame(in: visibleFrame, dock: resolvedDock, presentation: presentation),
            display: false
        )
        panel.ignoresMouseEvents = false
        panel.alphaValue = 1
        panel.orderFrontRegardless()
        panel.contentView?.layoutSubtreeIfNeeded()
        panel.displayIfNeeded()
        CATransaction.flush()
        if EdgeCommandPanelLogoEntrance.plays(for: entrance), let content = panelContentView {
            EdgeCommandPanelLogoEntrance.play(on: content, cornerRadius: EdgeCommandPanelPlacement.expandedCornerRadius)
            CATransaction.flush()
        }
    }

    /// Fresh appearance: the window grows out of the edge tab's frame while a
    /// static skeleton fills it; live content cascades in once the morph lands.
    private func morphPanel(_ panel: NSPanel, from tabFrame: NSRect, to frame: NSRect) {
        let store = DictationOverlayController.shared.store
        panel.ignoresMouseEvents = false
        guard !MotionPreference.current.reduceMotion else {
            store.contentRevealed = true
            panel.setFrame(frame, display: true)
            NSAnimationContext.runAnimationGroup { $0.duration = 0.15; panel.animator().alphaValue = 1 }
            return
        }
        store.contentRevealed = false
        panel.setFrame(tabFrame, display: true)
        panel.alphaValue = 1
        NSAnimationContext.runAnimationGroup({ context in
            context.duration = 0.34
            context.timingFunction = CAMediaTimingFunction(controlPoints: 0.32, 0.72, 0, 1)
            panel.animator().setFrame(frame, display: true)
        }, completionHandler: {
            store.contentRevealed = true
        })
    }

    /// Live panels fill the window until WP-30/31/32 give them an intrinsic height, so they keep fixed heights.
    /// The outcome takes the live panel's place at its own height.
    private func fittingHeight(for presentation: EdgeCommandPanelPresentation, maximum: CGFloat) -> CGFloat? {
        switch presentation {
        case .commands, .meetingSuggestion:
            return panelContentView?.expandedFittingHeight().map { min($0, maximum) }
        case .live:
            let overlay = DictationOverlayController.shared
            if overlay.store.headerLanding != nil {
                return panelContentView?.expandedFittingHeight().map { min($0, maximum) }
            }
            guard EdgeCommandOutcomeVisibility.outcome(
                overlay.outcomeStore.outcome,
                isShowingLiveFeedback: model?.isShowingLiveFeedback == true,
                phase: overlay.store.phase
            ) != nil else { return nil }
            return panelContentView?.expandedFittingHeight().map { min($0, maximum) }
        case .collapsed:
            return nil
        }
    }

    /// The dock and its display. With no saved dock: top center of the main display, under the camera.
    private func resolveDock(for panel: NSPanel) -> (EdgeCommandPanelDock, NSScreen?) {
        // A hidden tab can sit past the edge, off every display.
        if let dock { return (dock, panel.screen ?? hiddenTabScreen ?? activeScreen()) }
        if let saved = EdgeCommandPanelDock(
            rawEdge: SettingsStorage.shared.edgePanelDockEdge,
            offset: SettingsStorage.shared.edgePanelDockOffset
        ) {
            return (saved, activeScreen())
        }
        let main = NSScreen.screens.first
        let frame = main?.frame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        let dock = EdgeCommandPanelPlacement.defaultDock(
            screenFrame: frame,
            auxiliaryTopLeftArea: main?.auxiliaryTopLeftArea,
            auxiliaryTopRightArea: main?.auxiliaryTopRightArea
        )
        return (dock, main)
    }

    /// M20: the hidden tab slides out from its edge (opacity only with Reduce Motion).
    func slideTabIn(_ panel: NSPanel, on visibleFrame: NSRect) {
        guard let dock else { return }
        let frame = EdgeCommandPanelPlacement.frame(in: visibleFrame, dock: dock, presentation: .collapsed)
        panel.ignoresMouseEvents = false
        let reduceMotion = MotionPreference.current.reduceMotion
        panel.setFrame(
            reduceMotion ? frame : EdgeCommandPanelPlacement.retractedFrame(frame, edge: dock.edge),
            display: false
        )
        NSAnimationContext.runAnimationGroup { context in
            context.duration = reduceMotion ? 0.12 : 0.22
            context.timingFunction = CAMediaTimingFunction(controlPoints: 0.23, 1, 0.32, 1)
            panel.animator().setFrame(frame, display: true)
            panel.animator().alphaValue = 1
        }
    }

    /// M20: the tab slides back into its edge (opacity only with Reduce Motion).
    func slideTabOut(_ panel: NSPanel) {
        guard let dock else { return }
        panel.ignoresMouseEvents = true
        let reduceMotion = MotionPreference.current.reduceMotion
        NSAnimationContext.runAnimationGroup { context in
            context.duration = reduceMotion ? 0.12 : 0.18
            context.timingFunction = CAMediaTimingFunction(controlPoints: 0.23, 1, 0.32, 1)
            if !reduceMotion {
                panel.animator().setFrame(
                    EdgeCommandPanelPlacement.retractedFrame(panel.frame, edge: dock.edge),
                    display: true
                )
            }
            panel.animator().alphaValue = 0
        }
    }

    func activeScreen() -> NSScreen? {
        NSScreen.screens.first { NSMouseInRect(NSEvent.mouseLocation, $0.frame, false) }
    }
}
