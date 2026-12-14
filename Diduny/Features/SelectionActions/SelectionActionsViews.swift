import AppKit
import Observation
import SwiftUI

/// What the selection button and its menu draw; `SelectionActionsController` changes it.
@MainActor
@Observable
final class SelectionActionsModel {
    struct Row: Identifiable {
        let id: Int
        let icon: String
        let title: String
        var subtitle: String?
        let run: () -> Void
    }

    /// The logo has popped in.
    var logoShown = false
    /// The words next to the logo; nil after the phrase limit.
    var phrase: String?
    /// The words are open.
    var isOpen = false
    /// A short confirmation that replaces the button.
    var note: String?

    var header = ""
    var rows: [Row] = []
    var highlighted = 0
    /// No "…" button: its page (Hide in <App>, Settings…) is open, or the text is Diduny's own.
    var showsMore = false
    /// The translation of Diduny's own text, shown in the menu; empty while it is on its way.
    var result: String?
}

/// The Diduny logo on a 28 pt disc; the phrase opens to its right.
struct SelectionChipView: View {
    let model: SelectionActionsModel
    var onTap: () -> Void
    var onHover: (Bool) -> Void

    static let margin: CGFloat = 8

    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        Group {
            if let note = model.note {
                LogoPill(phase: .done, title: note, isOpen: true, isVisible: true)
            } else {
                chip.padding(Self.margin)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomLeading)
    }

    private var chip: some View {
        Button(action: onTap) {
            HStack(spacing: 6) {
                Image(nsImage: NSApp.applicationIconImage)
                    .resizable()
                    .frame(width: 18, height: 18)
                if model.isOpen, let phrase = model.phrase {
                    Text(verbatim: phrase)
                        .font(DS.Font.contentStrong)
                        .foregroundStyle(DS.Palette.text)
                        .lineLimit(1)
                        .fixedSize()
                        .padding(.trailing, 7)
                        .transition(reduceMotion ? .opacity : .opacity.combined(with: .offset(x: -4)))
                }
            }
            .padding(.horizontal, 5)
            .frame(height: 28)
            .background(Capsule().fill(DS.Palette.panel))
            .overlay(Capsule().strokeBorder(DS.Palette.tintBorder, lineWidth: 0.5))
            .shadow(color: .black.opacity(0.2), radius: 4, y: 2)
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .onHover(perform: onHover)
        .scaleEffect(model.logoShown || reduceMotion ? 1 : 0.5)
        .opacity(model.logoShown ? 1 : 0)
        // LogoBadge's spring, shortened to the prototype's 90 ms pop.
        .animation(reduceMotion ? .easeInOut(duration: 0.15) : .bouncy(duration: 0.09, extraBounce: 0.2), value: model.logoShown)
        .animation(reduceMotion ? .easeInOut(duration: 0.15) : DS.Motion.easeOut(model.isOpen ? 0.11 : 0.09), value: model.isOpen)
        .accessibilityLabel(model.phrase ?? "Diduny")
        .accessibilityIdentifier("selectionActions.button")
    }
}

/// The menu under the selection (DS.Menu: 262 wide, padding 4, rows 25, radius 8, row radius 5).
struct SelectionMenuView: View {
    let model: SelectionActionsModel
    var onMore: () -> Void

    static let margin: CGFloat = 16

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var appeared = false

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: DS.Space.sm) {
                Text(verbatim: model.header)
                    .font(DS.Font.caption)
                    .foregroundStyle(DS.Palette.secondary)
                    .lineLimit(1)
                Spacer(minLength: 0)
                if !model.showsMore {
                    Button(action: onMore) {
                        Text(verbatim: "…")
                            .font(DS.Font.caption)
                            .foregroundStyle(DS.Palette.secondary)
                            .frame(width: 26, height: 19)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel("More options")
                    .accessibilityIdentifier("selectionActions.more")
                }
            }
            .padding(.leading, DS.Space.sm)
            .padding(.trailing, DS.Space.xs)
            .frame(height: 23)
            if let result = model.result, !result.isEmpty {
                Text(verbatim: result)
                    .font(DS.Font.content)
                    .foregroundStyle(DS.Palette.text)
                    .lineLimit(12)
                    .fixedSize(horizontal: false, vertical: true)
                    .textSelection(.enabled)
                    .padding(.horizontal, DS.Space.sm)
                    .padding(.bottom, DS.Space.xs)
            }
            ForEach(model.rows) { row(for: $0) }
        }
        .padding(DS.Space.xs)
        .frame(width: 262)
        .background(RoundedRectangle(cornerRadius: DS.Radius.menu, style: .continuous).fill(DS.Palette.panel))
        .overlay(RoundedRectangle(cornerRadius: DS.Radius.menu, style: .continuous).strokeBorder(DS.Palette.line, lineWidth: 1))
        .shadow(color: .black.opacity(0.22), radius: 15, y: 10)
        .scaleEffect(appeared || reduceMotion ? 1 : 0.95, anchor: .topLeading)
        .opacity(appeared ? 1 : 0)
        .padding(Self.margin)
        .onAppear { withAnimation(reduceMotion ? .easeInOut(duration: 0.15) : DS.Motion.easeOut(0.12)) { appeared = true } }
        .accessibilityElement(children: .contain)
        .accessibilityIdentifier("selectionActions.menu")
    }

    private func row(for row: SelectionActionsModel.Row) -> some View {
        let isHighlighted = row.id == model.highlighted
        return Button(action: row.run) {
            HStack(alignment: .top, spacing: DS.Space.sm) {
                Image(systemName: row.icon)
                    .font(.system(size: 12))
                    .frame(width: 15, height: 15)
                    .foregroundStyle(isHighlighted ? Color.white : DS.Palette.secondary)
                VStack(alignment: .leading, spacing: 0) {
                    Text(verbatim: row.title)
                        .font(DS.Font.content)
                        .foregroundStyle(isHighlighted ? Color.white : DS.Palette.text)
                    if let subtitle = row.subtitle {
                        Text(verbatim: subtitle)
                            .font(DS.Font.caption)
                            .foregroundStyle(isHighlighted ? Color.white : DS.Palette.secondary)
                    }
                }
                .lineLimit(1)
                Spacer(minLength: 0)
            }
            .padding(.horizontal, DS.Space.sm)
            .padding(.vertical, DS.Space.xs)
            .frame(minHeight: DS.Size.menuRow)
            .background(RoundedRectangle(cornerRadius: DS.Radius.menuRow, style: .continuous)
                .fill(isHighlighted ? DS.Palette.accentFill : Color.clear))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { if $0 { model.highlighted = row.id } }
        .accessibilityLabel(row.title)
    }
}
