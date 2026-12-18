import AppKit
@testable import Diduny
import SwiftUI
import Testing

/// LIB-6: the read-only TextKit 2 text view.
@MainActor
struct SelectableTextViewTests {
    /// Hosts `view` in a Retina window, lays it out and returns the host and its text view.
    private func host(_ view: SelectableTextView, width: CGFloat = 400) throws -> (NSHostingView<AnyView>, NSTextView, RetinaHostingWindow) {
        let host = NSHostingView(rootView: AnyView(view.frame(width: width)))
        let window = RetinaHostingWindow(hosting: host)
        host.frame = CGRect(origin: .zero, size: host.fittingSize)
        host.layoutSubtreeIfNeeded()
        let textView = try #require(Self.find(NSTextView.self, in: host))
        return (host, textView, window)
    }

    private static func find<T: NSView>(_ type: T.Type, in view: NSView) -> T? {
        if let match = view as? T { return match }
        for child in view.subviews { if let match = find(type, in: child) { return match } }
        return nil
    }

    private static let marker = NSAttributedString.Key("SelectableTextViewTests.marker")

    @Test func showsTheText_readOnly_selectable_onTextKit2() throws {
        let text = "[00:01] Speaker 1: Hello\n\n[00:05] Speaker 2: Привіт, Café"
        let (_, textView, window) = try host(SelectableTextView(text: text, accessibilityIdentifier: "recordings.result.text"))
        defer { window.contentView = nil }
        #expect(textView.string == text)
        #expect(!textView.isEditable)
        #expect(textView.isSelectable)
        #expect(textView.accessibilityIdentifier() == "recordings.result.text")
        // Still TextKit 2 after layout and drawing (the TextKit 1 fallback would drop the text layout manager).
        _ = RetinaHost.render(SelectableTextView(text: text))
        #expect(textView.textLayoutManager != nil)
    }

    @Test func anEqualStringKeepsTheStorage_aNewOneReplacesIt() throws {
        let text = String(repeating: "Some words in a line. ", count: 200)
        let (host, textView, window) = try host(SelectableTextView(text: text))
        defer { window.contentView = nil }
        let storage = try #require(textView.textContentStorage?.textStorage)
        storage.addAttribute(Self.marker, value: true, range: NSRange(location: 0, length: 4))

        host.rootView = AnyView(SelectableTextView(text: String(text)).frame(width: 400)) // equal, maybe another buffer
        host.layoutSubtreeIfNeeded()
        #expect(storage.attribute(Self.marker, at: 0, effectiveRange: nil) != nil, "equal text: storage kept")

        host.rootView = AnyView(SelectableTextView(text: text + "!").frame(width: 400))
        host.layoutSubtreeIfNeeded()
        #expect(textView.string == text + "!")
        #expect(storage.attribute(Self.marker, at: 0, effectiveRange: nil) == nil, "new text: storage replaced")

        host.rootView = AnyView(SelectableTextView(text: text + "!", color: .systemRed).frame(width: 400))
        host.layoutSubtreeIfNeeded()
        #expect(textView.textContentStorage?.textStorage?.attribute(.foregroundColor, at: 0, effectiveRange: nil) as? NSColor == .systemRed)
    }

    @Test func heightFitsTheLines() throws {
        let font = DS.Font.bodyNSFont
        let line = ceil(font.ascender - font.descender + font.leading)
        let one = RetinaHost.fittingSize(SelectableTextView(text: "One line").frame(width: 400)).height
        #expect(abs(one - line) <= 2, "one line: \(one) vs \(line)")
        let ten = RetinaHost.fittingSize(SelectableTextView(text: (1 ... 10).map { "Line \($0)" }.joined(separator: "\n"),
                                                            lineSpacing: 3).frame(width: 400)).height
        #expect(abs(ten - (10 * line + 10 * 3)) <= 6, "ten lines: \(ten) vs \(10 * line + 30)")
        let wrapped = RetinaHost.fittingSize(SelectableTextView(text: String(repeating: "word ", count: 200)).frame(width: 200)).height
        #expect(wrapped > 5 * line, "a long line wraps at the width")
    }

    @Test func scrollingVariant_hasItsOwnScrollViewAndFindBar() throws {
        let text = String(repeating: "A line of a long clipboard entry.\n", count: 400)
        let host = NSHostingView(rootView: SelectableTextView(text: text, sizing: .scrolls, inset: 10).frame(width: 300, height: 200))
        let window = RetinaHostingWindow(hosting: host)
        defer { window.contentView = nil }
        host.frame = CGRect(x: 0, y: 0, width: 300, height: 200)
        host.layoutSubtreeIfNeeded()
        let scroll = try #require(Self.find(NSScrollView.self, in: host))
        let textView = try #require(scroll.documentView as? NSTextView)
        #expect(textView.usesFindBar)
        #expect(!textView.isEditable)
        #expect(textView.string == text)
        #expect(scroll.frame.height <= 200)
        #expect(textView.textLayoutManager != nil)
    }
}
