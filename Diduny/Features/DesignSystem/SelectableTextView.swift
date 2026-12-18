import AppKit
import SwiftUI

extension DS.Font {
    /// AppKit twins of the SwiftUI fonts, for `SelectableTextView`.
    static let bodyNSFont = NSFont.systemFont(ofSize: 13)
    static let contentNSFont = NSFont.systemFont(ofSize: 12.5)
}

extension DS.Palette {
    /// AppKit twins of the asset colours; dynamic, so light and dark switch without a rebuild.
    static let textNSColor = NSColor(named: "TextPrimary") ?? .labelColor
    static let secondaryNSColor = NSColor(named: "TextSecondary") ?? .secondaryLabelColor
}

/// Read-only, selectable text in a TextKit 2 `NSTextView` (LIB-6, docs/specs/perf/04-library-notes-pages.md).
/// A SwiftUI `Text` lays out and re-lays out the whole string on every rebuild; this view keeps its text storage
/// while the string is unchanged and lays out only for a new (text, width) pair.
///
/// TextKit 2 only: the view is made with `usingTextLayoutManager: true` and nothing here touches the TextKit 1
/// layout manager property (reading it once switches the view to TextKit 1 for good). Guard rule `textkit1-access`.
struct SelectableTextView: NSViewRepresentable {
    enum Sizing {
        /// As tall as the text, inside an outer scroll view (no nested scrolling).
        case fitsContent
        /// Its own scroll view, with the standard find bar (⌘F).
        case scrolls
    }

    let text: String
    var font: NSFont = DS.Font.bodyNSFont
    var color: NSColor = DS.Palette.textNSColor
    var lineSpacing: CGFloat = 0
    var sizing: Sizing = .fitsContent
    /// Space around the text inside the view (the palette preview's 10 pt).
    var inset: CGFloat = 0
    var accessibilityIdentifier: String?

    final class Coordinator {
        var text: String?
        var font: NSFont?
        var color: NSColor?
        var lineSpacing: CGFloat?
        /// Bumped whenever the text storage is replaced.
        var contentVersion = 0
        /// Sizes measured for the current content, by proposed width (SwiftUI asks for a few widths per pass).
        var measured: [CGFloat: CGSize] = [:]
        /// Layouts run by `sizeThatFits`, for tests.
        var layoutPasses = 0
    }

    func makeCoordinator() -> Coordinator { Coordinator() }

    func makeNSView(context: Context) -> NSView {
        let textView = NSTextView(usingTextLayoutManager: true)
        textView.isEditable = false
        textView.isSelectable = true
        textView.isRichText = false
        textView.importsGraphics = false
        textView.drawsBackground = false
        textView.allowsUndo = false
        textView.textContainerInset = NSSize(width: inset, height: inset)
        textView.textContainer?.lineFragmentPadding = 0
        textView.textContainer?.widthTracksTextView = true
        textView.setAccessibilityIdentifier(accessibilityIdentifier)
        apply(to: textView, context: context)

        switch sizing {
        case .fitsContent:
            textView.isVerticallyResizable = false
            textView.isHorizontallyResizable = false
            return textView
        case .scrolls:
            textView.isVerticallyResizable = true
            textView.isHorizontallyResizable = false
            textView.autoresizingMask = [.width]
            textView.minSize = .zero
            textView.maxSize = NSSize(width: CGFloat.greatestFiniteMagnitude, height: CGFloat.greatestFiniteMagnitude)
            textView.textContainer?.containerSize = NSSize(width: 0, height: CGFloat.greatestFiniteMagnitude)
            textView.usesFindBar = true
            textView.isIncrementalSearchingEnabled = true
            let scrollView = NSScrollView()
            scrollView.drawsBackground = false
            scrollView.hasVerticalScroller = true
            scrollView.hasHorizontalScroller = false
            scrollView.autohidesScrollers = true
            scrollView.borderType = .noBorder
            scrollView.documentView = textView
            scrollView.setAccessibilityIdentifier(accessibilityIdentifier.map { "\($0).scroll" })
            return scrollView
        }
    }

    func updateNSView(_ view: NSView, context: Context) {
        guard let textView = Self.textView(in: view) else { return }
        textView.setAccessibilityIdentifier(accessibilityIdentifier)
        apply(to: textView, context: context)
    }

    func sizeThatFits(_ proposal: ProposedViewSize, nsView: NSView, context: Context) -> CGSize? {
        guard let textView = Self.textView(in: nsView) else { return nil }
        let proposed = proposal.width.flatMap { $0.isFinite && $0 > 0 ? $0 : nil }
        if sizing == .scrolls {
            // Like a SwiftUI ScrollView: the offered height; with none offered, the text's own height (a frame's
            // maxHeight caps it).
            if let height = proposal.height, height.isFinite {
                return CGSize(width: proposed ?? measure(textView, width: nil, context: context)?.width ?? 0, height: height)
            }
            return measure(textView, width: proposed, context: context)
        }
        return measure(textView, width: proposed, context: context)
    }

    private func measure(_ textView: NSTextView, width proposed: CGFloat?, context: Context) -> CGSize? {
        guard let layout = textView.textLayoutManager, let container = textView.textContainer else { return nil }
        let width = proposed ?? CGFloat.greatestFiniteMagnitude
        let coordinator = context.coordinator
        if let size = coordinator.measured[width] { return size }
        container.size = NSSize(width: max(0, width - 2 * inset), height: CGFloat.greatestFiniteMagnitude)
        layout.ensureLayout(for: layout.documentRange)
        coordinator.layoutPasses += 1
        let used = layout.usageBoundsForTextContainer
        let size = CGSize(width: proposed ?? ceil(used.width + 2 * inset), height: ceil(used.height + 2 * inset))
        if coordinator.measured.count > 8 { coordinator.measured = [:] }
        coordinator.measured[width] = size
        // Leave the container at the view's own width; the frame SwiftUI sets keeps it there afterwards.
        if textView.bounds.width > 0 {
            container.size = NSSize(width: max(0, textView.bounds.width - 2 * inset), height: CGFloat.greatestFiniteMagnitude)
        }
        return size
    }

    // MARK: - Content

    static func textView(in view: NSView) -> NSTextView? {
        (view as? NSTextView) ?? ((view as? NSScrollView)?.documentView as? NSTextView)
    }

    /// Replaces the text storage only when the text or its look changed; equal strings cost a comparison
    /// (identity first), so a SwiftUI rebuild of the inspector does no layout work here.
    private func apply(to textView: NSTextView, context: Context) {
        let coordinator = context.coordinator
        guard coordinator.text != text || coordinator.font != font || coordinator.color != color
            || coordinator.lineSpacing != lineSpacing
        else { return }
        let paragraph = NSMutableParagraphStyle()
        paragraph.lineSpacing = lineSpacing
        let attributed = NSAttributedString(string: text, attributes: [
            .font: font, .foregroundColor: color, .paragraphStyle: paragraph,
        ])
        if let storage = textView.textContentStorage?.textStorage {
            storage.setAttributedString(attributed)
        } else {
            textView.textStorage?.setAttributedString(attributed)
        }
        coordinator.text = text
        coordinator.font = font
        coordinator.color = color
        coordinator.lineSpacing = lineSpacing
        coordinator.contentVersion += 1
        coordinator.measured = [:]
    }
}
