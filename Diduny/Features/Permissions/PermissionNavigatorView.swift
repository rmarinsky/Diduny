import AppKit
import Observation
import SwiftUI

@MainActor
@Observable
final class PermissionNavigatorModel {
    var permission: PermissionType
    var arrowEdge: PermissionNavigatorArrowEdge = .left
    var isGranted = false
    var isVisible = false

    init(permission: PermissionType) {
        self.permission = permission
    }
}

/// Option C compact floating guide anchored to the edge of macOS System Settings.
/// Shows the exact control to flip next to the running Diduny build and pulses once when granted.
struct PermissionNavigatorView: View {
    /// Width of card (248) + arrow (22) + spacing (4) + outer padding (8).
    static let arrowInclusiveWidth: CGFloat = 282

    let model: PermissionNavigatorModel
    let onClose: () -> Void

    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private var appDisplayName: String {
        (Bundle.main.object(forInfoDictionaryKey: "CFBundleName") as? String) ?? "Diduny"
    }

    var body: some View {
        HStack(spacing: DS.Space.xs) {
            if model.arrowEdge == .left {
                arrowIndicator(systemName: "arrow.left")
            }

            card
                .frame(width: 248)
                .floatingGlassShell(cornerRadius: DS.Radius.floatingShell)

            if model.arrowEdge == .right {
                arrowIndicator(systemName: "arrow.right")
            }
        }
        .padding(DS.Space.xs)
        .scaleEffect(model.isVisible || reduceMotion ? 1 : DS.Motion.popScale)
        .opacity(model.isVisible ? 1 : 0)
        .animation(
            reduceMotion
                ? DS.Motion.reduced
                : DS.Motion.easeOut(DS.Motion.m19FloatingEntrance.duration),
            value: model.isVisible
        )
        .accessibilityElement(children: .contain)
        .accessibilityIdentifier("permissionNavigator")
    }

    @ViewBuilder
    private var card: some View {
        if model.isGranted {
            HStack(spacing: DS.Space.sm) {
                PanelIconTile(symbol: "checkmark", style: .ok, pulsesOnAppear: true)
                VStack(alignment: .leading, spacing: 2) {
                    Text("Access granted")
                        .font(DS.Font.headline)
                        .foregroundStyle(DS.Palette.text)
                    Text("Returning to Diduny...")
                        .font(DS.Font.caption)
                        .foregroundStyle(DS.Palette.secondary)
                }
                Spacer(minLength: 0)
            }
            .padding(DS.Panel.padding)
        } else {
            VStack(alignment: .leading, spacing: DS.Space.sm) {
                HStack(alignment: .top, spacing: DS.Space.sm) {
                    Text(instructionText)
                        .font(DS.Font.contentStrong)
                        .foregroundStyle(DS.Palette.text)
                        .fixedSize(horizontal: false, vertical: true)
                    Spacer(minLength: 0)
                    PanelIconButton(kind: .close, action: onClose)
                }

                // Visual replica of the Diduny row inside System Settings.
                HStack(spacing: DS.Space.sm) {
                    Image(nsImage: NSApp.applicationIconImage)
                        .resizable()
                        .frame(width: 22, height: 22)
                        .clipShape(RoundedRectangle(cornerRadius: 5, style: .continuous))
                        .accessibilityHidden(true)
                    Text(verbatim: appDisplayName)
                        .font(DS.Font.contentStrong)
                        .foregroundStyle(DS.Palette.text)
                        .lineLimit(1)
                    Spacer(minLength: 0)
                    controlPreview
                }
                .padding(.horizontal, DS.Space.sm)
                .padding(.vertical, 7)
                .floatingGlassWell(cornerRadius: DS.Radius.box)

                if let secondaryHint {
                    Text(secondaryHint)
                        .font(DS.Font.caption)
                        .foregroundStyle(DS.Palette.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            .padding(DS.Panel.padding)
        }
    }

    @ViewBuilder
    private var controlPreview: some View {
        if model.permission == .calendars {
            Text("Full Access")
                .font(DS.Font.captionStrong)
                .foregroundStyle(DS.Palette.text)
                .padding(.horizontal, 7)
                .padding(.vertical, 3)
                .background(DS.Palette.card, in: RoundedRectangle(cornerRadius: 5, style: .continuous))
                .overlay(
                    RoundedRectangle(cornerRadius: 5, style: .continuous)
                        .strokeBorder(DS.Palette.line, lineWidth: 1)
                )
        } else {
            // Static visual preview of an enabled macOS toggle switch.
            ZStack(alignment: .trailing) {
                Capsule()
                    .fill(DS.Palette.accentFill)
                    .frame(width: 30, height: 17)
                Circle()
                    .fill(Color.white)
                    .frame(width: 13, height: 13)
                    .padding(2)
            }
            .accessibilityHidden(true)
        }
    }

    private func arrowIndicator(systemName: String) -> some View {
        Image(systemName: systemName)
            .font(.system(size: 12, weight: .semibold))
            .foregroundStyle(DS.Palette.accent)
            .frame(width: 22, height: 22)
            .floatingGlassShell(cornerRadius: 11)
            .accessibilityHidden(true)
    }

    private var instructionText: LocalizedStringKey {
        switch model.permission {
        case .calendars:
            "Select Full Access next to Diduny."
        case .screenRecording:
            "Turn on Diduny, then click Quit & Reopen."
        case .microphone, .accessibility, .inputMonitoring, .speechRecognition:
            "Turn on the switch next to Diduny."
        }
    }

    private var secondaryHint: LocalizedStringKey? {
        switch model.permission {
        case .accessibility, .inputMonitoring:
            "If Diduny is not in the list, click +."
        case .screenRecording:
            "Diduny opens back right where you left off."
        case .microphone, .calendars, .speechRecognition:
            nil
        }
    }
}
