import SwiftUI

/// Live transcript (design-spec 4.18): `box` fill, radius 8, padding 10, 12.5 `text` at line
/// height 18.1, paragraphs 6 apart, fixed height (down to half beside a notice). Text starts at the top; once the box is full it
/// scrolls so the newest line stays visible.
struct TranscriptBox<Content: View>: View {
    let height: CGFloat
    /// Changing value that keeps the box pinned to the newest line while the user stays near the bottom.
    var autoScrollKey: AnyHashable? = nil
    @ViewBuilder var content: () -> Content

    @State private var isPinnedToBottom = true
    private static var bottomAnchorID: String { "livePanel.transcript.bottom" }

    var body: some View {
        ScrollViewReader { proxy in
            scrollView
                .onChange(of: autoScrollKey) { _, _ in
                    // macOS 14 cannot tell whether the user scrolled up; there the default bottom anchor follows the text.
                    guard #available(macOS 15.0, *), isPinnedToBottom else { return }
                    proxy.scrollTo(Self.bottomAnchorID, anchor: .bottom)
                }
        }
        // Shrinks to half when a notice needs the room, so the controls stay inside the fixed panel.
        .frame(minHeight: height / 2, idealHeight: height, maxHeight: height)
        .mask {
            VStack(spacing: 0) {
                Color.black.opacity(0.25).frame(height: 2)
                Color.black.opacity(0.75).frame(height: 4)
                Color.black
            }
        }
        .floatingGlassWell(cornerRadius: DS.Radius.box)
        .accessibilityIdentifier("livePanel.transcript")
    }

    @ViewBuilder
    private var scrollView: some View {
        let base = ScrollView(.vertical) {
            VStack(alignment: .leading, spacing: 6) {
                content()
                Color.clear.frame(height: 1).id(Self.bottomAnchorID)
            }
            .font(DS.Font.content)
            .foregroundStyle(DS.Palette.text)
            .lineSpacing(DS.Font.LineSpacing.content)
            .frame(maxWidth: .infinity, minHeight: height - DS.Size.boxPadding * 2, alignment: .topLeading)
            .padding(DS.Size.boxPadding)
        }
        .defaultScrollAnchor(.bottom)

        if #available(macOS 15.0, *) {
            base.onScrollGeometryChange(for: Bool.self) { geometry in
                let maxOffset = max(0, geometry.contentSize.height - geometry.containerSize.height)
                return geometry.contentOffset.y >= maxOffset - 24
            } action: { _, nearBottom in
                isPinnedToBottom = nearBottom
            }
        } else {
            base
        }
    }
}

/// No live text (4.18): same size and fill as the transcript, a centred title (13 `text`) and
/// detail (11.5 `secondary`, at most 230 wide), 6 apart, padding 16.
struct CalmBox: View {
    let title: LocalizedStringKey
    let detail: LocalizedStringKey
    let height: CGFloat
    /// Optional link under the detail, for example "Turn on live transcript" (WP-30).
    var action: (title: LocalizedStringKey, id: String, run: () -> Void)?

    var body: some View {
        VStack(spacing: 6) {
            Text(title)
                .font(DS.Font.body)
                .foregroundStyle(DS.Palette.text)
                .accessibilityIdentifier("livePanel.calm.title")
            Text(detail)
                .font(DS.Font.meta)
                .foregroundStyle(DS.Palette.secondary)
                .frame(maxWidth: DS.Size.calmDetailMaxWidth)
                .fixedSize(horizontal: false, vertical: true)
                .accessibilityIdentifier("livePanel.calm.detail")
            if let action {
                InlineLink(title: action.title, action: action.run)
                    .font(DS.Font.meta)
                    .accessibilityIdentifier(action.id)
            }
        }
        .multilineTextAlignment(.center)
        .padding(DS.Space.lg)
        .frame(maxWidth: .infinity)
        .frame(minHeight: height / 2, idealHeight: height, maxHeight: height)
        .floatingGlassWell(cornerRadius: DS.Radius.box)
        .accessibilityElement(children: .contain)
        .accessibilityIdentifier("livePanel.calm")
    }
}

/// Outcome result text (4.18): `box`, radius 8, padding 10, 12.5 at 18.1; as tall as the text
/// up to 170, then it scrolls.
struct ResultBox: View {
    let text: String

    var body: some View {
        CappedHeightLayout(maxHeight: DS.Size.resultMaxHeight) {
            ScrollView(.vertical) {
                Text(verbatim: text)
                    .font(DS.Font.content)
                    .foregroundStyle(DS.Palette.text)
                    .lineSpacing(DS.Font.LineSpacing.content)
                    .textSelection(.enabled)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(DS.Size.boxPadding)
            }
        }
        .floatingGlassWell(cornerRadius: DS.Radius.box)
        .accessibilityIdentifier("outcome.result")
    }
}

/// Takes its one child's height for the proposed width, capped at `maxHeight`.
private struct CappedHeightLayout: Layout {
    let maxHeight: CGFloat

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache _: inout ()) -> CGSize {
        guard let child = subviews.first else { return .zero }
        let natural = child.sizeThatFits(ProposedViewSize(width: proposal.width, height: nil))
        return CGSize(width: proposal.width ?? natural.width, height: min(natural.height, maxHeight))
    }

    func placeSubviews(in bounds: CGRect, proposal _: ProposedViewSize, subviews: Subviews, cache _: inout ()) {
        subviews.first?.place(at: bounds.origin, proposal: ProposedViewSize(bounds.size))
    }
}
