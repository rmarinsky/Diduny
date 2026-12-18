import AppKit
import KeyboardShortcuts
import SwiftUI

/// Menu bar "Processing": Cloud or Local writes what "Use one engine for everything" writes with
/// Diduny Cloud or Whisper (decision 12 DEFAULT). Shows nil (no tick) while modes use different engines.
struct MenuBarProcessingModeSelection {
    private let settings: SettingsStorage
    private(set) var provider: TranscriptionProvider?

    init(settings: SettingsStorage = .shared) {
        self.settings = settings
        provider = Self.displayed(settings)
    }

    mutating func select(_ provider: TranscriptionProvider) {
        let engine: EngineID = provider == .cloud ? .didunyCloud : .whisper
        guard let caps = Self.capabilities(engine) else { return }
        settings.modeDefaults.apply(ModeEngineRules.useOneEngineForEverything(caps))
        self.provider = Self.displayed(settings)
    }

    private static func capabilities(_ id: EngineID) -> EngineCapabilities? {
        ProviderRegistry.shared.module(id: id.rawValue).flatMap { EngineCapabilities.make($0, activeWhisperModel: nil) }
    }

    private static func displayed(_ settings: SettingsStorage) -> TranscriptionProvider? {
        let available = [EngineID.didunyCloud, .whisper].compactMap(capabilities)
        switch ModeEngineRules.displayedUniformEngine(defaults: settings.modeDefaults, available: available) {
        case .didunyCloud: return .cloud
        case .whisper: return .local
        default: return nil
        }
    }
}

/// Runs a closure when its menu item is chosen.
final class ActionMenuItem: NSMenuItem {
    private let handler: () -> Void

    init(_ title: String, key: String = "", handler: @escaping () -> Void) {
        self.handler = handler
        super.init(title: title, action: #selector(run), keyEquivalent: key)
        target = self
    }

    @available(*, unavailable)
    required init(coder _: NSCoder) { fatalError("init(coder:) is not supported") }

    @objc private func run() { handler() }
}

/// The menu bar item. Its menu is rebuilt each time it opens, so titles, meetings and devices
/// are current; meeting rows that need more than text (timeline, next-meeting card) are SwiftUI.
@MainActor final class StatusMenuController: NSObject, NSMenuDelegate {
    private let statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
    private let menu = NSMenu()
    private let builder: () -> StatusMenuBuilder
    /// Made once: KeyboardShortcuts observes each item it shows a shortcut on.
    private lazy var recordingItems = builder().recordingItems()

    init(appState: AppState, builder: @escaping () -> StatusMenuBuilder) {
        self.builder = builder
        super.init()
        menu.delegate = self
        menu.autoenablesItems = false
        statusItem.menu = menu
        guard let button = statusItem.button else { return }
        let label = PassthroughHostingView(rootView: StatusItemLabel { [weak self] size in
            self?.statusItem.length = max(22, size.width + 8)
        }.environment(appState))
        label.translatesAutoresizingMaskIntoConstraints = false
        button.addSubview(label)
        NSLayoutConstraint.activate([
            label.centerXAnchor.constraint(equalTo: button.centerXAnchor),
            label.centerYAnchor.constraint(equalTo: button.centerYAnchor),
        ])
        button.setAccessibilityLabel("Diduny")
        menuNeedsUpdate(menu)
    }

    func menuNeedsUpdate(_ menu: NSMenu) {
        // A copy made since the last (idle-rate) tick is listed at once.
        ClipboardHistoryService.shared.poll()
        menu.removeAllItems()
        var menuBuilder = builder()
        menuBuilder.reusedRecordingItems = recordingItems
        menuBuilder.items().forEach(menu.addItem)
    }
}

/// Clicks go to the status bar button underneath, which opens the menu.
private final class PassthroughHostingView<Content: View>: NSHostingView<Content> {
    override func hitTest(_: NSPoint) -> NSView? { nil }
}

/// Recording state icon and the next meeting, shown in the menu bar.
private struct StatusItemLabel: View {
    let onSize: (CGSize) -> Void

    var body: some View {
        HStack(spacing: 5) {
            MenuBarIconView()
            CalendarMenuLabel().font(.system(size: 13))
        }
        .fixedSize()
        .background(GeometryReader { proxy in
            Color.clear
                .onAppear { onSize(proxy.size) }
                .onChange(of: proxy.size) { _, size in onSize(size) }
        })
    }
}

@MainActor struct StatusMenuBuilder {
    struct Actions {
        var toggleRecording: () -> Void
        var toggleTranslation: () -> Void
        var toggleMeeting: () -> Void
        var toggleMeetingTranslation: () -> Void
        var batchFilesAndURLs: () -> Void
        var openMainWindow: (MainSection) -> Void
        var checkForUpdates: () -> Void
    }

    let appState: AppState
    let audioDeviceManager: AudioDeviceManager
    let connection: CalendarConnection
    let actions: Actions
    var now = Date()
    var processingMode = MenuBarProcessingModeSelection()
    /// Recording items made earlier; their titles and availability are refreshed instead of recreated.
    var reusedRecordingItems: [NSMenuItem]?
    /// Where the recording items' shortcuts are read; tests inject a fake (test-plan T5-HK-40).
    var hotkeys: HotkeyRegistrar = KeyboardShortcutsRegistrar.shared
    var board: ProcessingBoard = .shared
    var clipboard: ClipboardHistoryService = .shared
    var settings: SettingsStorage = .shared

    func items() -> [NSMenuItem] {
        var items = calendarItems()
        if !items.isEmpty { items.append(.separator()) }
        items += recordingItems()
        items += workItems()
        items += [.separator(), inputItem(), .separator()]
        items += [
            ActionMenuItem(String(localized: "Open Diduny")) { actions.openMainWindow(.overview) },
            ActionMenuItem(String(localized: "Recordings")) { actions.openMainWindow(.recordings) },
            ActionMenuItem(String(localized: "Notes")) { actions.openMainWindow(.notes) },
            clipboardItem(),
            batchItem(),
            .separator(),
            ActionMenuItem(String(localized: "Check for Updates…")) { actions.checkForUpdates() },
            settingsItem(),
            ActionMenuItem(String(localized: "Quit"), key: "q") { NSApplication.shared.terminate(nil) },
        ]
        return items
    }

    // MARK: Meetings

    func calendarItems() -> [NSMenuItem] {
        let configuration = connection.configuration
        let meetings = connection.agendaMeetings.filter { configuration.showWithoutLink || $0.meetingURL != nil }
        guard configuration.connected || !meetings.isEmpty else { return [] }
        let timeline = CalendarTimeline(meetings: meetings, now: now)
        var items = [hosted(size: CalendarTimelineView.size(timeline)) { close in
            CalendarTimelineView(timeline: timeline, hideNames: configuration.hideNames,
                                 onOpen: { close(); actions.openMainWindow(.meetings) })
        }]
        if let next = meetings.filter({ $0.end > now }).min(by: { $0.start < $1.start }) {
            items.append(hosted(size: NextMeetingCard.size) { close in
                NextMeetingCard(meeting: next, now: now, hideNames: configuration.hideNames, recordOnJoin: configuration.recordOnJoin) { record in
                    close()
                    join(next, record: record)
                }
            })
        }
        let agenda = CalendarMeeting.agenda(meetings, now: now)
            .filter { configuration.showTomorrow || Calendar.current.isDate($0.day, inSameDayAs: now) }
        if agenda.isEmpty {
            items.append(disabled(String(localized: "No upcoming meetings")))
        }
        for day in agenda {
            items.append(.sectionHeader(title: dayTitle(day.day)))
            items += day.meetings.map(row)
        }
        return items
    }

    func row(_ meeting: CalendarMeeting) -> NSMenuItem {
        let phase = meeting.phase(at: now)
        let title = connection.configuration.hideNames ? String(localized: "Meeting")
            : meeting.title.count > 40 ? String(meeting.title.prefix(39)) + "…" : meeting.title
        let times = meeting.start.formatted(date: .omitted, time: .shortened) + " – " + meeting.end.formatted(date: .omitted, time: .shortened)
        let item = NSMenuItem(title: times + "   " + title, action: nil, keyEquivalent: "")
        item.attributedTitle = Self.rowTitle(times: times, title: title, phase: phase,
                                             tentative: meeting.myResponse == .tentative || meeting.myResponse == .pending)
        let symbol = phase == .current ? "dot.radiowaves.left.and.right" : meeting.meetingURL == nil ? "person.2.fill" : "video.fill"
        item.image = NSImage(systemSymbolName: symbol, accessibilityDescription: nil)
        if phase == .past {
            // Ended meetings stay for context; an item with a submenu would always be enabled.
            item.isEnabled = false
        } else {
            item.submenu = details(meeting)
        }
        return item
    }

    /// Start–end in a fixed column (digits monospaced, tab stop after the widest time), then the title.
    static func rowTitle(times: String, title: String, phase: CalendarTimeline.Phase, tentative: Bool) -> NSAttributedString {
        let font = NSFont.monospacedDigitSystemFont(ofSize: NSFont.systemFontSize, weight: phase == .current ? .semibold : .regular)
        let sample = Calendar.current.date(from: DateComponents(year: 2026, month: 1, day: 1, hour: 22, minute: 58)) ?? Date()
        let widest = sample.formatted(date: .omitted, time: .shortened) + " – " + sample.formatted(date: .omitted, time: .shortened)
        let column = (widest as NSString).size(withAttributes: [.font: font]).width + 14
        let paragraph = NSMutableParagraphStyle()
        paragraph.tabStops = [NSTextTab(textAlignment: .left, location: column)]
        var attributes: [NSAttributedString.Key: Any] = [.font: font, .paragraphStyle: paragraph]
        if phase == .past { attributes[.foregroundColor] = NSColor.disabledControlTextColor }
        let text = NSMutableAttributedString(string: times + "\t" + title, attributes: attributes)
        if tentative {
            let range = NSRange(location: (times + "\t").utf16.count, length: title.utf16.count)
            text.addAttribute(.underlineStyle, value: NSUnderlineStyle.single.rawValue | NSUnderlineStyle.patternDot.rawValue, range: range)
        }
        return text
    }

    func details(_ meeting: CalendarMeeting) -> NSMenu {
        let menu = NSMenu()
        menu.autoenablesItems = false
        let configuration = connection.configuration
        if let url = meeting.meetingURL {
            menu.addItem(ActionMenuItem(String(localized: "Join")) { join(meeting, record: configuration.recordOnJoin) })
            if !configuration.recordOnJoin {
                menu.addItem(ActionMenuItem(String(localized: "Join and record")) { join(meeting, record: true) })
            }
            menu.addItem(ActionMenuItem(String(localized: "Copy meeting link")) { CalendarMeeting.copyLink(url) })
        } else {
            menu.addItem(ActionMenuItem(String(localized: "Record meeting")) { join(meeting, record: true) })
        }
        if let link = meeting.calendarAppURL {
            menu.addItem(ActionMenuItem(String(localized: "Open in Calendar")) { NSWorkspace.shared.open(link) })
        }
        if connection.canBlock(meeting) {
            let connection = connection
            menu.addItem(.separator())
            let blocked = connection.blockedAccounts(for: meeting).map { connection.accountName(id: $0) }
            if !blocked.isEmpty {
                menu.addItem(disabled(String(localized: "Busy also in: \(blocked.joined(separator: ", "))")))
            }
            let isBlocked = connection.isBlocked(meeting)
            menu.addItem(ActionMenuItem(isBlocked ? String(localized: "Don't block this event")
                                                  : String(localized: "Block my other calendars")) {
                connection.setBlocked(meeting, !isBlocked)
            })
        }
        guard !configuration.hideNames else { return menu }
        var info = [meeting.scheduleLine, meeting.calendarTitle, meeting.location,
                    meeting.organizer.map { String(localized: "Organized by \($0.displayName)") },
                    meeting.attendees.map { CalendarMeeting.attendeeSummary($0) }].compactMap { $0 }
        if let notes = meeting.notes {
            info += notes.components(separatedBy: .newlines).filter { !$0.isEmpty }.prefix(4)
                .map { $0.count > 60 ? String($0.prefix(59)) + "…" : $0 }
        }
        if !info.isEmpty { menu.addItem(.separator()) }
        info.forEach { menu.addItem(disabled($0)) }
        return menu
    }

    private func join(_ meeting: CalendarMeeting, record: Bool) {
        let connection = connection
        Task {
            if let message = await connection.joinFromMenu(meeting, record: record) {
                DictationOverlayController.shared.showInfo(message: message, duration: 5)
            }
        }
    }

    private func dayTitle(_ day: Date) -> String {
        let date = day.formatted(.dateTime.weekday(.abbreviated).day().month(.abbreviated))
        return Calendar.current.isDate(day, inSameDayAs: now)
            ? String(localized: "Today (\(date))") : String(localized: "Tomorrow (\(date))")
    }

    private func hosted<Content: View>(size: CGSize, _ content: (_ close: @escaping () -> Void) -> Content) -> NSMenuItem {
        let item = NSMenuItem()
        let close: () -> Void = { [weak item] in
            // A row in a submenu: tracking ends for the menu the status item opened.
            var root = item?.menu
            while let parent = root?.supermenu { root = parent }
            root?.cancelTracking()
        }
        let view = NSHostingView(rootView: content(close))
        view.frame = NSRect(origin: .zero, size: size)
        item.view = view
        return item
    }

    /// Which recordings are being transcribed or getting notes; each opens its recording.
    func workItems() -> [NSMenuItem] {
        let ordered = board.ordered
        guard !ordered.isEmpty else { return [] }
        var items: [NSMenuItem] = [.separator(), .sectionHeader(title: String(localized: "Working on"))]
        for (id, work) in ordered {
            let title = RecordingsLibraryStorage.shared.recordings.first { $0.id == id }?.displayTitle ?? String(localized: "Recording")
            let short = title.count > 40 ? String(title.prefix(39)) + "…" : title
            let item = ActionMenuItem(ProcessingBoard.line(work, title: short)) { MainWindowController.shared.showRecording(id: id) }
            item.image = NSImage(systemSymbolName: work.kind == .notes ? "list.bullet.rectangle" : "waveform",
                                 accessibilityDescription: nil)
            items.append(item)
        }
        return items
    }

    private func disabled(_ title: String) -> NSMenuItem {
        let item = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        item.isEnabled = false
        return item
    }

    // MARK: Recording

    func recordingItems() -> [NSMenuItem] {
        let states = [appState.recordingState, appState.translationRecordingState,
                      appState.meetingRecordingState, appState.meetingTranslationRecordingState]
        let specs: [(title: String, shortcut: KeyboardShortcuts.Name, action: () -> Void)] = [
            (recordingTitle, .toggleRecording, actions.toggleRecording),
            (translationTitle, .toggleTranslation, actions.toggleTranslation),
            (meetingTitle, .toggleMeetingRecording, actions.toggleMeeting),
            (meetingTranslationTitle, .toggleMeetingTranslation, actions.toggleMeetingTranslation),
        ]
        let items = reusedRecordingItems ?? specs.map { spec in
            let item = ActionMenuItem(spec.title, handler: spec.action)
            item.setShortcut(for: spec.shortcut)
            return item
        }
        for (index, item) in items.enumerated() where index < specs.count {
            item.title = specs[index].title
            item.setShortcut(hotkeys.getShortcut(for: specs[index].shortcut))
            var others = states
            others.remove(at: index)
            item.isEnabled = !isBlocked(states[index], by: others)
        }
        return items
    }

    /// An idle mode is unavailable while another mode records or processes.
    private func isBlocked(_ state: RecordingState, by others: [RecordingState]) -> Bool {
        state == .idle && others.contains { $0 == .recording || $0 == .processing }
    }

    private var recordingTitle: String {
        switch appState.recordingState {
        case .recording: String(localized: "Stop Dictation")
        case .processing: String(localized: "Processing Dictation…")
        default: String(localized: "Dictation")
        }
    }

    private var translationTitle: String {
        switch appState.translationRecordingState {
        case .recording: String(localized: "Stop Translation")
        case .processing: String(localized: "Processing Translation…")
        default: String(localized: "Translation \(translationTargetLabel)")
        }
    }

    private var meetingTitle: String {
        switch appState.meetingRecordingState {
        case .recording: String(localized: "Stop Meeting")
        case .processing: String(localized: "Processing Meeting…")
        default: String(localized: "Meeting")
        }
    }

    private var meetingTranslationTitle: String {
        switch appState.meetingTranslationRecordingState {
        case .recording: String(localized: "Stop Meeting Translation")
        case .processing: String(localized: "Processing Meeting Translation…")
        default: String(localized: "Meeting Translation \(SettingsStorage.shared.resolveTranslationLanguagePair().displayLabel)")
        }
    }

    private var translationTargetLabel: String {
        SettingsStorage.shared.effectiveDictationTranslationTargetLanguage.uppercased()
    }

    // MARK: Clipboard

    /// The history, newest first, in a list that scrolls; clicking a row copies it back, without a new entry.
    func clipboardItem() -> NSMenuItem {
        let item = NSMenuItem(title: String(localized: "Clipboard"), action: nil, keyEquivalent: "")
        let menu = NSMenu()
        menu.autoenablesItems = false
        let store = clipboard.store
        let entries = store.entries
        if settings.clipboardRetention == .never { menu.addItem(disabled(String(localized: "Clipboard history is off"))) }
        if entries.isEmpty {
            if settings.clipboardRetention != .never { menu.addItem(disabled(String(localized: "Nothing copied yet"))) }
        } else {
            let list = hosted(size: ClipboardMenuList.size(count: entries.count, visibleRows: settings.clipboardMenuVisibleRows)) { close in
                ClipboardMenuList(entries: entries, thumbnailURL: store.thumbnailURL(for:)) { entry in
                    clipboard.copyToPasteboard(entry)
                    close()
                }
            }
            menu.addItem(list)
            menu.addItem(.separator())
            menu.addItem(ActionMenuItem(String(localized: "Show All \(entries.count) Items")) { actions.openMainWindow(.clipboard) })
        }
        item.submenu = menu
        return item
    }

    // MARK: Input, windows, app

    /// One submenu for where audio comes from and where it is processed.
    func inputItem() -> NSMenuItem {
        let isCloud = processingMode.provider == .cloud
        let isLocal = processingMode.provider == .local
        let item = NSMenuItem(title: String(localized: "Input: \(microphoneLabel) · \(isCloud ? String(localized: "Cloud") : String(localized: "Local"))"),
                              action: nil, keyEquivalent: "")
        let menu = NSMenu()
        menu.autoenablesItems = false
        menu.addItem(.sectionHeader(title: String(localized: "Processing")))
        let cloud = ActionMenuItem(String(localized: "Cloud")) {
            guard AuthService.shared.isLoggedIn else {
                DictationOverlayController.shared.showInfo(message: String(localized: "Log in to use cloud processing"), duration: 3.0)
                actions.openMainWindow(.account)
                return
            }
            var mode = processingMode
            mode.select(.cloud)
        }
        cloud.state = isCloud ? .on : .off
        let local = ActionMenuItem(String(localized: "Local")) {
            var mode = processingMode
            mode.select(.local)
        }
        local.state = isLocal ? .on : .off
        menu.addItem(cloud)
        menu.addItem(local)
        menu.addItem(.sectionHeader(title: String(localized: "Microphone")))
        let effectiveUID = audioDeviceManager.effectiveDeviceUID(preferred: appState.preferredDeviceUID)
        let systemDefault = ActionMenuItem(String(localized: "System Default")) { appState.preferredDeviceUID = nil }
        systemDefault.state = effectiveUID == nil ? .on : .off
        menu.addItem(systemDefault)
        for device in audioDeviceManager.availableDevices {
            let deviceItem = ActionMenuItem(deviceLabel(device)) { appState.preferredDeviceUID = device.uid }
            deviceItem.state = effectiveUID == device.uid ? .on : .off
            menu.addItem(deviceItem)
        }
        item.submenu = menu
        return item
    }

    private var microphoneLabel: String {
        if let uid = audioDeviceManager.effectiveDeviceUID(preferred: appState.preferredDeviceUID),
           let device = audioDeviceManager.device(forUID: uid) {
            return device.name
        }
        return String(localized: "System Default")
    }

    private func deviceLabel(_ device: AudioDevice) -> String {
        var label = device.name
        if device.transportType != .unknown, device.transportType != .builtIn {
            label += " (\(device.transportType.displayName))"
        }
        if device.isDefault {
            label += String(localized: " — Default")
        }
        return label
    }

    private func batchItem() -> NSMenuItem {
        let item = ActionMenuItem(MainWindowController.batchComposerActionTitle, key: "b", handler: actions.batchFilesAndURLs)
        item.keyEquivalentModifierMask = [.command, .shift]
        return item
    }

    private func settingsItem() -> NSMenuItem {
        ActionMenuItem(String(localized: "Settings…"), key: ",") { actions.openMainWindow(.general) }
    }
}
