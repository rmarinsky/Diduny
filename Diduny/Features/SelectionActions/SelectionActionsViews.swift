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
        /// Drawn in place of the icon: a rewrite style's emoji.
        var emoji: String?
        let title: String
        var subtitle: String?
        /// "AI" at the row's trailing edge: the row sends the text to a language model.
        var isAI = false
        /// The row opens a second menu next to it (Rewrite: its styles) while it is highlighted.
        var opensSubmenu = false
        /// The digit key that runs the row (the offer after a paste), drawn after "AI".
        var digit: Int?
        let run: () -> Void
    }

    /// The logo has popped in.
    var logoShown = false
    /// The words next to the logo; nil after the phrase limit.
    var phrase: String?
    /// The words are open.
    var isOpen = false
    /// The button's size: 1 is a 28 pt disc with 12.5 pt words (Settings > Mistyping > Button size).
    var scale: CGFloat = 1
    /// A → key after the words: the right arrow opens the styles (the offer after a paste).
    var showsArrowKey = false
    /// A short confirmation that replaces the button.
    var note: String?

    var header = ""
    var rows: [Row] = []
    var highlighted = 0
    /// No "…" button: its page (Hide in <App>, Settings…) is open, or the text is Diduny's own.
    var showsMore = false
    /// The translation of Diduny's own text, shown in the menu; empty while it is on its way.
    var result: String?
    /// Where the row that opens the second menu is, in the menu's hosting view (y down).
    var submenuAnchor: CGRect = .zero
    /// The menu sits above the button (no room below), so it grows upward out of it.
    var menuOpensUp = false
}

/// The Diduny logo on a disc (28 pt at `model.scale` 1); the phrase opens to its right.
struct SelectionChipView: View {
    let model: SelectionActionsModel
    var onTap: () -> Void
    var onHover: (Bool) -> Void

    /// Room around the button for its shadow and the hover growth.
    static let margin: CGFloat = 10

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var isHovered = false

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
        let scale = model.scale
        return Button(action: onTap) {
            HStack(spacing: 6 * scale) {
                Image(nsImage: .didunyLogo)
                    .resizable()
                    .frame(width: 18 * scale, height: 18 * scale)
                if model.isOpen, let phrase = model.phrase {
                    Text(verbatim: phrase)
                        .font(.system(size: 12.5 * scale, weight: .semibold))
                        .foregroundStyle(DS.Palette.text)
                        .lineLimit(1)
                        .fixedSize()
                        .padding(.trailing, model.showsArrowKey ? 0 : 7 * scale)
                        .transition(reduceMotion ? .opacity : .opacity.combined(with: .offset(x: -4)))
                    if model.showsArrowKey {
                        ArrowKey(scale: scale).padding(.trailing, 5 * scale).transition(.opacity)
                    }
                }
            }
            .padding(.horizontal, 5 * scale)
            .frame(height: 28 * scale)
            .background(Capsule().fill(DS.Palette.panel))
            .overlay(Capsule().strokeBorder(DS.Palette.tintBorder, lineWidth: 0.5))
            .shadow(color: .black.opacity(0.2), radius: 4, y: 2)
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .onHover { inside in
            isHovered = inside
            onHover(inside)
        }
        // LogoBadge's 1.15 spring; no growth under Reduce Motion.
        .scaleEffect(isHovered && !reduceMotion ? 1.15 : 1, anchor: .leading)
        .animation(.bouncy(duration: 0.3, extraBounce: 0.15), value: isHovered)
        .scaleEffect(model.logoShown || reduceMotion ? 1 : 0.5)
        .opacity(model.logoShown ? 1 : 0)
        // LogoBadge's spring, shortened to the prototype's 90 ms pop.
        .animation(reduceMotion ? .easeInOut(duration: 0.15) : .bouncy(duration: 0.09, extraBounce: 0.2), value: model.logoShown)
        .animation(reduceMotion ? .easeInOut(duration: 0.15) : DS.Motion.easeOut(model.isOpen ? 0.11 : 0.09), value: model.isOpen)
        .accessibilityLabel(model.phrase ?? "Diduny")
        .accessibilityIdentifier("selectionActions.button")
    }
}

/// The → key in the offer after a paste. It pulses twice when it shows (motion register M21), then rests.
private struct ArrowKey: View {
    let scale: CGFloat

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var isLarge = false

    var body: some View {
        Text(verbatim: "→")
            .font(.system(size: 11 * scale, weight: .semibold))
            .foregroundStyle(DS.Palette.secondary)
            .frame(width: 18 * scale, height: 18 * scale)
            .background(RoundedRectangle(cornerRadius: 4 * scale, style: .continuous).fill(DS.Palette.chip))
            .scaleEffect(isLarge ? 1.15 : 1)
            .accessibilityHidden(true)
            .task {
                guard !reduceMotion else { return }
                for _ in 0 ..< 4 {
                    withAnimation(DS.Motion.easeOut(0.2)) { isLarge.toggle() }
                    try? await Task.sleep(for: .milliseconds(200))
                }
            }
    }
}

/// The menu under the selection (DS.Menu: 262 wide, padding 4, rows 25, radius 8, row radius 5).
struct SelectionMenuView: View {
    let model: SelectionActionsModel
    var onMore: () -> Void
    var onHover: (Bool) -> Void = { _ in }
    /// The pointer moved onto a row.
    var onHighlight: () -> Void = {}

    static let margin: CGFloat = 16

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var appeared = false

    var body: some View {
        let isCard = SelectionActionRules.showsResultCard(model.result)
        return VStack(alignment: .leading, spacing: 0) {
            if !model.header.isEmpty { header.padding(.horizontal, isCard ? DS.Space.sm : 0).padding(.top, isCard ? DS.Space.xs : 0) }
            if isCard, let result = model.result {
                card(result)
            } else if let result = model.result, !result.isEmpty {
                Text(verbatim: result)
                    .font(DS.Font.content)
                    .foregroundStyle(DS.Palette.text)
                    .lineLimit(12)
                    .fixedSize(horizontal: false, vertical: true)
                    .textSelection(.enabled)
                    .padding(.horizontal, DS.Space.sm)
                    .padding(.bottom, DS.Space.xs)
            }
            if !isCard { ForEach(model.rows) { row(for: $0) } }
        }
        .padding(isCard ? 0 : DS.Space.xs)
        .frame(width: isCard ? Self.cardWidth : 262)
        .background(RoundedRectangle(cornerRadius: isCard ? DS.Radius.panel : DS.Radius.menu, style: .continuous).fill(DS.Palette.panel))
        .overlay(RoundedRectangle(cornerRadius: isCard ? DS.Radius.panel : DS.Radius.menu, style: .continuous)
            .strokeBorder(DS.Palette.line, lineWidth: 1))
        .shadow(color: .black.opacity(0.22), radius: 15, y: 10)
        .onHover(perform: onHover)
        // Grows out of the button, which is at the menu's leading corner.
        .scaleEffect(appeared || reduceMotion ? 1 : 0.6, anchor: model.menuOpensUp ? .bottomLeading : .topLeading)
        .opacity(appeared ? 1 : 0)
        .padding(Self.margin)
        .coordinateSpace(name: "selectionMenu")
        .onAppear { withAnimation(reduceMotion ? .easeInOut(duration: 0.15) : DS.Motion.easeOut(0.12)) { appeared = true } }
        .accessibilityElement(children: .contain)
        .accessibilityIdentifier("selectionActions.menu")
    }

    /// A long result: a wider card with the text in paragraphs, a scroll inside, and the rows as buttons below.
    static let cardWidth: CGFloat = 440

    @ViewBuilder private func card(_ result: String) -> some View {
        ScrollView {
            Text(verbatim: result)
                .font(DS.Font.body)
                .lineSpacing(4)
                .foregroundStyle(DS.Palette.text)
                .textSelection(.enabled)
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(.horizontal, DS.Space.lg)
                .padding(.bottom, DS.Space.md)
        }
        .frame(maxHeight: 230)
        .fixedSize(horizontal: false, vertical: true)
        Rectangle().fill(DS.Palette.line).frame(height: 1)
        HStack(spacing: DS.Space.sm) {
            ForEach(model.rows) { row in
                let isHighlighted = row.id == model.highlighted
                Button(action: row.run) {
                    Text(verbatim: row.title)
                        .font(DS.Font.contentStrong)
                        .foregroundStyle(isHighlighted ? Color.white : DS.Palette.text)
                        .padding(.horizontal, DS.Space.md)
                        .frame(height: 28)
                        .background(RoundedRectangle(cornerRadius: DS.Radius.segment, style: .continuous)
                            .fill(isHighlighted ? DS.Palette.accentFill : DS.Palette.chip))
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .onHover { if $0 { model.highlighted = row.id } }
            }
            Spacer(minLength: 0)
        }
        .padding(.horizontal, DS.Space.lg)
        .padding(.vertical, DS.Space.md)
    }

    private var header: some View {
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
    }

    private func row(for row: SelectionActionsModel.Row) -> some View {
        let isHighlighted = row.id == model.highlighted
        return Button(action: row.run) {
            HStack(alignment: .top, spacing: DS.Space.sm) {
                Group {
                    if let emoji = row.emoji {
                        Text(verbatim: emoji).font(.system(size: 12))
                    } else {
                        Image(systemName: row.icon).font(.system(size: 12))
                    }
                }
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
                if row.isAI {
                    Text("AI")
                        .font(DS.Font.caption)
                        .foregroundStyle(isHighlighted ? Color.white : DS.Palette.secondary)
                }
                if let digit = row.digit {
                    Text(verbatim: "\(digit)")
                        .font(DS.Font.caption.monospacedDigit())
                        .foregroundStyle(isHighlighted ? Color.white : DS.Palette.secondary)
                        .frame(width: 15, height: 15)
                        .background(RoundedRectangle(cornerRadius: 4, style: .continuous)
                            .fill(isHighlighted ? Color.white.opacity(0.2) : DS.Palette.chip))
                }
                if row.opensSubmenu {
                    Image(systemName: "chevron.right")
                        .font(.system(size: 9, weight: .semibold))
                        .frame(height: 15)
                        .foregroundStyle(isHighlighted ? Color.white : DS.Palette.secondary)
                }
            }
            .padding(.horizontal, DS.Space.sm)
            .padding(.vertical, DS.Space.xs)
            // At least one row high; a row with a subtitle is as tall as its two lines.
            .frame(minHeight: DS.Size.menuRow)
            .fixedSize(horizontal: false, vertical: true)
            .background(RoundedRectangle(cornerRadius: DS.Radius.menuRow, style: .continuous)
                .fill(isHighlighted ? DS.Palette.accentFill : Color.clear))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover {
            guard $0 else { return }
            model.highlighted = row.id
            onHighlight()
        }
        .background {
            if row.opensSubmenu {
                GeometryReader { proxy in
                    let frame = proxy.frame(in: .named("selectionMenu"))
                    Color.clear
                        .onAppear { model.submenuAnchor = frame }
                        .onChange(of: frame) { _, new in model.submenuAnchor = new }
                }
            }
        }
        .accessibilityLabel(row.isAI ? "\(row.title), \(String(localized: "AI"))" : row.title)
    }
}
