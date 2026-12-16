import AppKit
@testable import Diduny
import SwiftUI
import Testing

/// Settings > Styles and the selected-text menu with its AI rows, in light and dark. No pixel assertion;
/// PNGs go to `$SCREENSHOT_DIR/pages` for review.
@MainActor
final class StylesRenderTests {
    private static let outputDirectory: URL? = ProcessInfo.processInfo.environment["SCREENSHOT_DIR"]
        .map { URL(fileURLWithPath: $0).appendingPathComponent("pages", isDirectory: true) }
    private let box = IsolatedSettings("StylesRenderTests")

    private func write(_ view: some View, name: String, appearance: String) throws {
        // The page and the menu fade in when they appear; the run loop turns until they are in.
        let host = NSHostingView(rootView: view)
        host.appearance = NSAppearance(named: appearance == "light" ? .aqua : .darkAqua)
        let window = RetinaHostingWindow(hosting: host)
        defer { window.contentView = nil }
        host.frame = CGRect(origin: .zero, size: host.fittingSize)
        host.layoutSubtreeIfNeeded()
        RunLoop.main.run(until: Date().addingTimeInterval(0.5))
        let bitmap = try #require(host.bitmapImageRepForCachingDisplay(in: host.bounds))
        host.cacheDisplay(in: host.bounds, to: bitmap)
        let png = try #require(bitmap.representation(using: .png, properties: [:]))
        #expect(!png.isEmpty)
        if let directory = Self.outputDirectory {
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
            try png.write(to: directory.appendingPathComponent("\(name)-\(appearance).png"))
        }
    }

    @Test("Styles page renders to a PNG", arguments: ["light", "dark"])
    func page(_ appearance: String) throws {
        box.settings.rewriteProvider = .claude
        let page = StylesSettingsView(settings: box.settings)
            .frame(width: 760, height: 820)
            .background(DS.Palette.window)
        try write(page, name: "styles", appearance: appearance)
    }

    @Test("the menu draws a style's emoji and the AI mark", arguments: ["light", "dark"])
    func menu(_ appearance: String) throws {
        let model = SelectionActionsModel()
        model.header = "\"The release goes out on Friday\""
        model.rows = [
            .init(id: 0, icon: "translate", title: "Instant Translate", subtitle: "fast, word for word") {},
            .init(id: 1, icon: "translate", title: "Translate", subtitle: "natural, with your vocabulary", isAI: true) {},
            .init(id: 2, icon: "pencil.line", title: "Rewrite", isAI: true) {},
            .init(id: 3, icon: "", emoji: "💼", title: "Professional", isAI: true) {},
            .init(id: 4, icon: "doc.on.doc", title: "Copy") {},
        ]
        model.highlighted = 1
        try write(SelectionMenuView(model: model, onMore: {}).fixedSize().background(DS.Palette.window), name: "styles-menu", appearance: appearance)
    }

    @Test("a long rewrite shows as a card 440 pt wide that scrolls past 230 pt of text", arguments: ["light", "dark"])
    func resultCard(_ appearance: String) throws {
        let model = SelectionActionsModel()
        model.showsMore = true
        model.header = "🙂 Friendly · AI"
        let paragraph = "Hi Olena! I wanted to check on the November report: we agreed on Friday, and I have not seen it yet. "
        model.result = Array(repeating: paragraph + paragraph, count: 6).joined(separator: "\n\n")
        model.rows = [
            .init(id: 0, icon: "text.insert", title: "Replace") {},
            .init(id: 1, icon: "pencil.line", title: "Another style") {},
            .init(id: 2, icon: "doc.on.doc", title: "Copy") {},
        ]
        let view = SelectionMenuView(model: model, onMore: {}).fixedSize()
        let size = NSHostingView(rootView: view).fittingSize
        #expect(size.width == SelectionMenuView.cardWidth + 2 * SelectionMenuView.margin)
        // Header, 230 pt of text, the line and the buttons; the rest of the text scrolls.
        #expect(size.height > 230 + 2 * SelectionMenuView.margin && size.height < 340 + 2 * SelectionMenuView.margin)
        try write(view.background(DS.Palette.window), name: "styles-result-card", appearance: appearance)
    }

    @Test("the offer after a paste shows its question and a → key", arguments: ["light", "dark"])
    func offer(_ appearance: String) throws {
        func width(arrow: Bool) -> CGFloat {
            let model = SelectionActionsModel()
            model.logoShown = true
            model.phrase = "Rewrite?"
            model.isOpen = true
            model.showsArrowKey = arrow
            return NSHostingView(rootView: SelectionChipView(model: model, onTap: {}, onHover: { _ in }).fixedSize()).fittingSize.width
        }
        // The key is 18 pt wide, after the words.
        #expect(width(arrow: true) > width(arrow: false) + 10)
        let model = SelectionActionsModel()
        model.logoShown = true
        model.phrase = "Rewrite?"
        model.isOpen = true
        model.showsArrowKey = true
        let view = SelectionChipView(model: model, onTap: {}, onHover: { _ in }).fixedSize()
        try write(view.background(DS.Palette.window), name: "styles-offer", appearance: appearance)
    }
}
