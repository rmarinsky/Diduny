import Foundation
import Observation

/// The clipboard history window: search, the selected row and what a pick does.
@MainActor
@Observable
final class HistoryPaletteModel {
    @ObservationIgnored private let service: ClipboardHistoryService
    @ObservationIgnored private let settings: SettingsStorage
    /// Called after a picked entry is on the clipboard: the window closes and pastes.
    @ObservationIgnored var onPicked: () -> Void = {}

    /// A new search starts from the first row.
    var query = "" { didSet { selectedID = nil } }
    /// Bumped each time the palette is shown so the search field takes the keys again
    /// when the same panel is reused. Clicks that resign search do not bump this.
    var shownCount = 0
    private var selectedID: UUID?

    /// The filtered list for one revision of the entries and one query (CLIP-1).
    @ObservationIgnored private var entriesMemo: (revision: Int, needle: String, entries: [ClipboardEntry])?
    #if DEBUG
        /// How many times the list was filtered, for tests.
        @ObservationIgnored private(set) var entriesBuilds = 0
    #endif

    func noteShown() { shownCount += 1 }

    init(service: ClipboardHistoryService = .shared, settings: SettingsStorage = .shared) {
        self.service = service
        self.settings = settings
    }

    /// "Keep the clipboard for" is "Never": nothing new is kept.
    var isOff: Bool { settings.clipboardRetention == .never }

    /// Rows in sight at once, as in the menu bar list; the rest scrolls.
    var visibleRows: Int { max(1, settings.clipboardMenuVisibleRows) }

    /// Newest first; the search reads the text and the source line, as on the Clipboard page.
    var entries: [ClipboardEntry] {
        let store = service.store
        let revision = store.entriesRevision
        let needle = query.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !needle.isEmpty else { return store.entries }
        if let entriesMemo, entriesMemo.revision == revision, entriesMemo.needle == needle { return entriesMemo.entries }
        let filtered = store.entries.filter { store.searchKey(for: $0).contains(needle) }
        entriesMemo = (revision, needle, filtered)
        #if DEBUG
            entriesBuilds += 1
        #endif
        return filtered
    }

    /// The selected row; the first one until Up or Down moves it.
    var selected: ClipboardEntry? {
        let entries = entries
        return entries.first { $0.id == selectedID } ?? entries.first
    }

    func thumbnailURL(for entry: ClipboardEntry) -> URL? {
        service.store.thumbnailURL(for: entry)
    }

    func imageURL(for entry: ClipboardEntry) -> URL? {
        service.store.imageURL(for: entry)
    }

    func select(_ entry: ClipboardEntry) {
        selectedID = entry.id
    }

    /// Down is +1, Up is -1; stops at both ends.
    func moveSelection(by delta: Int) {
        let entries = entries
        guard !entries.isEmpty else { return }
        let index = entries.firstIndex { $0.id == selectedID } ?? 0
        selectedID = entries[min(max(index + delta, 0), entries.count - 1)].id
    }

    /// Return: the selected row.
    func pickSelected() {
        if let selected { pick(selected) }
    }

    /// Puts the entry on the clipboard without closing or pasting.
    @discardableResult
    func copyOnly(_ entry: ClipboardEntry) -> Bool {
        service.copyToPasteboard(entry)
    }

    /// Puts the entry on the clipboard, adding no entry. Files that are all gone: nothing happens.
    func pick(_ entry: ClipboardEntry) {
        guard service.copyToPasteboard(entry) else { return }
        onPicked()
    }
}
