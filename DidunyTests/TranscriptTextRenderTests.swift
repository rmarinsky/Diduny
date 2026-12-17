import AppKit
@testable import Diduny
import SwiftUI
import Testing

/// LIB-6 safety net (C1): the five transcript text blocks as the app draws them today, in light and dark, for a
/// person to compare with the TextKit 2 view (no pixel gate). PNGs go to `$SCREENSHOT_DIR/transcripts`
/// (`before-<site>-<variant>.png`); without it they are rendered and dropped.
@MainActor
struct TranscriptTextRenderTests {
    enum Site: String, CaseIterable, Sendable, CustomTestStringConvertible {
        case result, processing, captions, groupPart, notesGroup, palette
        var testDescription: String { rawValue }

        var width: CGFloat { self == .palette ? 420 : 560 }
    }

    enum Variant: String, CaseIterable, Sendable, CustomTestStringConvertible {
        case light, dark
        var appearance: NSAppearance? { NSAppearance(named: self == .light ? .aqua : .darkAqua) }
        var testDescription: String { rawValue }
    }

    /// A transcript as `TimedTranscriptRenderer` shows it: `[mm:ss] Speaker N:` lines.
    static let sample: String = (0 ..< 24).map { index in
        let minutes = index * 7 / 60, seconds = index * 7 % 60
        let line = index % 3 == 0 ? "Café, Cafe\u{301}, пʼять, ґанок — we ship it on Friday." :
            "Let us look at the numbers once more before the review, then write the summary."
        return String(format: "[%02d:%02d] Speaker %d: ", minutes, seconds, index % 2 + 1) + line
    }.joined(separator: "\n\n")

    static let outputDirectory: URL? = ProcessInfo.processInfo.environment["SCREENSHOT_DIR"]
        .map { URL(fileURLWithPath: $0).appendingPathComponent("transcripts", isDirectory: true) }

    /// Today's SwiftUI `Text` at each site (modifiers copied from the views).
    @ViewBuilder static func before(_ site: Site) -> some View {
        switch site {
        case .result:
            Text(sample).font(DS.Font.body).lineSpacing(3).textSelection(.enabled)
                .frame(maxWidth: .infinity, alignment: .leading)
        case .processing:
            Text(sample).font(DS.Font.body).foregroundStyle(DS.Palette.secondary).textSelection(.enabled)
                .frame(maxWidth: .infinity, alignment: .leading)
        case .captions:
            ScrollView {
                Text(sample).textSelection(.enabled).font(DS.Font.body).frame(maxWidth: .infinity, alignment: .leading)
            }
            .frame(maxHeight: 190)
        case .groupPart:
            Text(sample).font(DS.Font.body).foregroundStyle(DS.Palette.text).textSelection(.enabled)
        case .notesGroup:
            Text(sample).font(DS.Font.body).foregroundStyle(DS.Palette.secondary).textSelection(.enabled)
        case .palette:
            ScrollView(.vertical) {
                Text(verbatim: sample).font(DS.Font.content).foregroundStyle(DS.Palette.text)
                    .lineSpacing(DS.Font.LineSpacing.content).textSelection(.enabled)
                    .frame(maxWidth: .infinity, alignment: .leading).padding(10)
            }
            .frame(height: 300)
        }
    }

    static func render(_ view: some View, site: Site, variant: Variant, name: String) throws {
        let content = view.frame(width: site.width, alignment: .leading).padding(DS.Panel.padding).background(DS.Palette.window)
        let bitmap = try #require(RetinaHost.render(content, appearance: variant.appearance))
        let png = try #require(bitmap.representation(using: .png, properties: [:]))
        #expect(!png.isEmpty)
        if let directory = outputDirectory {
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
            try png.write(to: directory.appendingPathComponent("\(name)-\(site.rawValue)-\(variant.rawValue).png"))
        }
    }

    /// The same blocks through `SelectableTextView` (LIB-6), as the sites now build them.
    @ViewBuilder static func after(_ site: Site) -> some View {
        switch site {
        case .result:
            SelectableTextView(text: sample, font: DS.Font.bodyNSFont, color: .labelColor, lineSpacing: 3)
                .frame(maxWidth: .infinity, alignment: .leading)
        case .processing:
            SelectableTextView(text: sample, color: DS.Palette.secondaryNSColor).frame(maxWidth: .infinity, alignment: .leading)
        case .captions:
            SelectableTextView(text: sample, color: .labelColor, sizing: .scrolls)
                .frame(maxWidth: .infinity, maxHeight: 190, alignment: .leading)
        case .groupPart:
            SelectableTextView(text: sample, color: DS.Palette.textNSColor)
        case .notesGroup:
            SelectableTextView(text: sample, color: DS.Palette.secondaryNSColor)
        case .palette:
            SelectableTextView(text: sample, font: DS.Font.contentNSFont, color: DS.Palette.textNSColor,
                               lineSpacing: DS.Font.LineSpacing.content, sizing: .scrolls, inset: 10)
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
                .frame(height: 300)
        }
    }

    @Test("TextKit 2 transcript text renders", arguments: Site.allCases, Variant.allCases)
    func after(_ site: Site, _ variant: Variant) throws {
        try Self.render(Self.after(site), site: site, variant: variant, name: "after")
    }

    @Test("Today's transcript text renders", arguments: Site.allCases, Variant.allCases)
    func before(_ site: Site, _ variant: Variant) throws {
        try Self.render(Self.before(site), site: site, variant: variant, name: "before")
    }
}
