import AppKit
@testable import Diduny
import Foundation
import Testing

@MainActor
private final class QuietPasteboard: ClipboardPasteboard {
    var changeCount = 0
    var types: [String] = []
    func string() -> String? { nil }
    func imageData() -> Data? { nil }
    func fileURLs() -> [URL] { [] }
    func write(text: String) { changeCount += 1 }
    func write(png: Data) { changeCount += 1 }
    func write(fileURLs: [URL]) { changeCount += 1 }
}

/// CLIP-1: the page and the palette filter once per change of their inputs.
@MainActor
final class ClipboardCachingTests {
    private let box = IsolatedSettings("ClipboardCachingTests")
    private let directory = FileManager.default.temporaryDirectory.appendingPathComponent("ClipboardCaching-\(UUID().uuidString)")
    private var now = Date(timeIntervalSince1970: 1_800_000_000)
    private lazy var store = ClipboardHistoryStore(directory: directory)
    private lazy var service = ClipboardHistoryService(store: store, pasteboard: QuietPasteboard(), settings: box.settings,
                                                       frontmostApp: { .unknown }, now: { [unowned self] in now }, isActive: true)
    private var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC")!
        return calendar
    }

    deinit { try? FileManager.default.removeItem(at: directory) }

    private func seed(_ count: Int) {
        for index in 0 ..< count {
            let app = ClipboardSourceApp(name: ReferenceClipboard.apps[index % ReferenceClipboard.apps.count], bundleID: "b\(index % 5)")
            let text = "\(ReferenceClipboard.words[index % ReferenceClipboard.words.count]) \(index)"
            let date = now.addingTimeInterval(-Double(count - index) * 1500)
            if index % 3 == 0 {
                _ = store.addDidunyText(text, origin: .dictated, app: app, date: date)
            } else {
                _ = store.addCopiedText(text, app: app, date: date)
            }
        }
    }

    @Test func pageDaysEqualReference() {
        seed(400)
        let page = ClipboardPageModel(service: service, settings: box.settings, calendar: calendar, now: { [unowned self] in now })
        for query in ReferenceClipboard.queries(from: store.entries, count: 60) {
            for filter in ClipboardPageModel.Filter.allCases {
                page.query = query
                page.filter = filter
                #expect(page.days == ReferenceClipboard.days(entries: store.entries, filter: filter, query: query,
                                                              calendar: calendar, now: now))
            }
        }
    }

    @Test func daysComputedOncePerQueryChange() {
        seed(50)
        let page = ClipboardPageModel(service: service, settings: box.settings, calendar: calendar, now: { [unowned self] in now })
        page.query = "deploy"
        for _ in 0 ..< 10 { _ = page.days }
        #expect(page.daysBuilds == 1)
        if let first = store.entries.first { page.copy(first) } // the "Copied" flash
        _ = page.days
        #expect(page.daysBuilds == 1, "a Copied flash does not regroup")
        _ = store.addCopiedText("deploy again", app: .unknown, date: now)
        _ = page.days
        #expect(page.daysBuilds == 2, "a new capture regroups once")
    }

    @Test func paletteSelectionUsesMemo() {
        seed(80)
        let palette = HistoryPaletteModel(service: service, settings: box.settings)
        palette.query = "e"
        for _ in 0 ..< 100 { palette.moveSelection(by: 1) }
        _ = palette.selected
        #expect(palette.entriesBuilds == 1)
        #expect(palette.entries == store.entries.filter { ClipboardPageModel.searchText(for: $0).contains("e") })
    }

    @Test func thumbnailLoaderRespectsMaxPixelSize() throws {
        let rep = try #require(NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 4000, pixelsHigh: 3000, bitsPerSample: 8,
                                                samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
                                                bytesPerRow: 0, bitsPerPixel: 0))
        let data = try #require(rep.representation(using: .png, properties: [:]))
        let url = directory.appendingPathComponent("big.png")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        try data.write(to: url)
        let image = try #require(ImageThumbnailLoader.decode(url, maxPixelSize: 1200))
        let cg = try #require(image.cgImage(forProposedRect: nil, context: nil, hints: nil))
        #expect(max(cg.width, cg.height) <= 1200)
        let text = directory.appendingPathComponent("not-an-image.txt")
        try Data("hello".utf8).write(to: text)
        #expect(ImageThumbnailLoader.decode(text, maxPixelSize: 1200) == nil)
    }
}
