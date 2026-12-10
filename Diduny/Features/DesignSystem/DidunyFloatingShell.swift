import AppKit
import SwiftUI

/// Unified adaptive floating window surface for Diduny's floating panels (Meeting Reminder,
/// Live Panel, Command Panel, Clipboard History, Permission Navigator).
///
/// Uses native macOS 26 Liquid Glass (`.glassEffect(.regular, in:)`) when available, and falls
/// back to AppKit `NSVisualEffectView` (`.popover`) on macOS 14 to 15.
struct DidunyFloatingShellModifier: ViewModifier {
    let cornerRadius: CGFloat

    private var shape: RoundedRectangle {
        RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
    }

    func body(content: Content) -> some View {
        if #available(macOS 26.0, *) {
            content
                .glassEffect(.regular.tint(DS.Palette.panel.opacity(0.16)), in: shape)
                .overlay(shape.strokeBorder(DS.Palette.line.opacity(0.40), lineWidth: 0.5).allowsHitTesting(false))
        } else {
            content
                .background {
                    ZStack {
                        FloatingVibrancyBackdrop(cornerRadius: cornerRadius)
                        shape.fill(DS.Palette.panel.opacity(0.54))
                    }
                    .clipShape(shape)
                }
                .overlay(shape.strokeBorder(DS.Palette.line, lineWidth: DS.Panel.borderWidth).allowsHitTesting(false))
        }
    }
}

/// Recessed translucent well inside a Liquid Glass floating window (route bar, live transcript box,
/// preview pane, permission row). Keeps text readable without blocking the glass refraction behind it.
struct DidunyFloatingWellModifier: ViewModifier {
    let cornerRadius: CGFloat

    private var shape: RoundedRectangle {
        RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
    }

    func body(content: Content) -> some View {
        if #available(macOS 26.0, *) {
            content
                .background(DS.Palette.box.opacity(0.36), in: shape)
                .overlay(shape.strokeBorder(DS.Palette.line.opacity(0.32), lineWidth: 0.5).allowsHitTesting(false))
        } else {
            content
                .background(DS.Palette.box.opacity(0.56), in: shape)
                .overlay(shape.strokeBorder(DS.Palette.line.opacity(0.45), lineWidth: 0.5).allowsHitTesting(false))
        }
    }
}

/// AppKit system vibrancy backdrop for macOS 14 to 15 (fallback when `.glassEffect` is unavailable).
private struct FloatingVibrancyBackdrop: NSViewRepresentable {
    let cornerRadius: CGFloat

    func makeNSView(context _: Context) -> NSVisualEffectView {
        let view = NSVisualEffectView()
        view.material = .popover
        view.blendingMode = .behindWindow
        view.state = .active
        view.wantsLayer = true
        view.layer?.cornerRadius = cornerRadius
        view.layer?.cornerCurve = .continuous
        view.layer?.masksToBounds = true
        return view
    }

    func updateNSView(_ nsView: NSVisualEffectView, context _: Context) {
        nsView.layer?.cornerRadius = cornerRadius
    }
}

extension View {
    func floatingGlassShell(cornerRadius: CGFloat = DS.Radius.floatingShell) -> some View {
        modifier(DidunyFloatingShellModifier(cornerRadius: cornerRadius))
    }

    func floatingGlassWell(cornerRadius: CGFloat = DS.Radius.box) -> some View {
        modifier(DidunyFloatingWellModifier(cornerRadius: cornerRadius))
    }
}
