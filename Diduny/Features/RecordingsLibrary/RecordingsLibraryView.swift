import SwiftUI

enum RecordingsInspectorSelection: Equatable {
    case recording(UUID, parentBatchID: UUID?)
    case batch(UUID)
    case batchComposer
    /// A calendar event of the day, by its occurrence key (`CalendarMeeting.reminderKey`).
    case event(String)
    /// A voice-note group of the day (`RecordingsDay.NotesGroup.key`).
    case notes(String)
    /// A group made with "Group" (`TranscriptionBatch.isRecordingGroup`).
    case group(UUID)
    /// Several recordings chosen with "Select several".
    case selection

    var parentBatchID: UUID? {
        guard case let .recording(_, parentBatchID) = self else { return nil }
        return parentBatchID
    }

    /// The list marks the recording open in the detail; selection mode has its own checkboxes.
    func marksRow(_ recordingID: UUID, isSelectionMode: Bool) -> Bool {
        guard !isSelectionMode else { return false }
        return opensRecording(recordingID)
    }

    func opensRecording(_ recordingID: UUID) -> Bool {
        guard case let .recording(id, _) = self else { return false }
        return id == recordingID
    }

    var backDestination: Self? {
        parentBatchID.map(Self.batch)
    }
}

/// Calendar is the day scale. List is the same recording rows search already shows, across days.
enum RecordingsPresentation: String, CaseIterable, Identifiable, Hashable {
    case calendar
    case list

    var id: String { rawValue }

    var title: String {
        switch self {
        case .calendar: String(localized: "Calendar")
        case .list: String(localized: "List")
        }
    }
}

struct RecordingsLibraryView: View {
    @State var storage = RecordingsLibraryStorage.shared
    @State var batchStorage = TranscriptionBatchStorage.shared
    @State var queueService = RecordingQueueService.shared
    @State var playbackService = AudioPlaybackService.shared
    @State private var searchText = ""
    /// Unused since LIB-1a (search keys live in the storage cache); listed in docs/specs/perf/results.md.
    @State private var searchIndex: [UUID: String] = [:]
    /// The rows that pass the search and filters; rebuilt once per change of an input (LIB-1a).
    @State private var matchingRecordings: [Recording] = []
    @State var segment: RecordingsSegment = .all
    @State var presentation = SettingsStorage.shared.recordingsPresentation
    @ObservedObject private var browserCalendar = BrowserCalendarConnection.shared
    /// Has Translation, YouTube and Batches, kept in the filter menu.
    @State var listFilter: RecordingTypeFilter?
    @State private var selectedCalendarIDs: Set<String> = []
    @State var inspectorSelection: RecordingsInspectorSelection?
    @State private var trimNavigationGuard: (() -> Bool)?
    @State var isSelectionMode = false
    @State var selectedRecordingIds = Set<UUID>()
    @State private var recordingToRetranscribe: Recording?
    @State private var batchLoadErrorMessage: String?
    @State var operationErrorMessage: String?
    @State var pendingDeletion: RecordingsDeletion?
    @State var flash: RecordingsFlash?
    @State var selectedDay = Date()
    @State var zoom: NotesZoom = .halfHour
    @State var expandedNotes: Set<String> = []
    @State var dayEvents: [CalendarMeeting] = []
    /// After a drag-detach the inspector puts the caret in the title.
    @State private var titleFocusRecordingID: UUID?
    /// After "Create group" the group inspector puts the caret in the name.
    @State var titleFocusGroupID: UUID?
    /// Groups whose parts are shown in the List.
    @State private var expandedGroups: Set<UUID> = []
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var dayCache = RecordingsDayCache()
    @State private var daysWithRecordings: Set<Date> = []

    enum RecordingTypeFilter: String, CaseIterable {
        case all = "All"
        case meetings = "Meetings"
        case voiceNotes = "Voice notes"
        case hasTranslation = "Has Translation"
        case files = "Files"
        case youtube = "YouTube"
        case batches = "Batches"

        /// The filter menu beside the segments; the rest are the segments themselves.
        static let menuCases: [Self] = [.hasTranslation, .youtube, .batches]

        var showsBatches: Bool {
            self == .batches
        }

        var menuTitle: String {
            switch self {
            case .hasTranslation: String(localized: "Has translation")
            case .youtube: String(localized: "YouTube")
            case .batches: String(localized: "Batches")
            default: String(localized: String.LocalizationValue(rawValue))
            }
        }

        func matches(_ recording: Recording) -> Bool {
            switch self {
            case .all:
                true
            case .meetings:
                recording.type.isMeetingLike
            case .voiceNotes:
                recording.type == .voice || recording.type == .translation
            case .hasTranslation:
                recording.translationTargetLanguageCode != nil
                    || recording.type == .translation
                    || recording.type == .meetingTranslation
            case .files:
                recording.type == .fileTranscription && !recording.isYouTubeVideo
            case .youtube:
                recording.isYouTubeVideo
            case .batches:
                false
            }
        }
    }

    // MARK: - Derived

    /// `rows` that pass the segment, the menu filter, the calendars and the search hits (nil: no search).
    static func filtered(_ rows: [Recording], hits: Set<UUID>?, segment: RecordingsSegment,
                         listFilter: RecordingTypeFilter?, calendars: Set<String>) -> [Recording] {
        rows.filter { recording in
            segment.matches(recording) && (listFilter?.matches(recording) ?? true)
                && recording.matchesCalendars(calendars)
                && (hits?.contains(recording.id) ?? true)
        }
    }

    /// Pause after the last keystroke before the list filters (P-04-1, recommended 180 ms). nil until the
    /// owner answers: the spec's fallback filters on every keystroke.
    static let searchDebounce: Duration? = nil

    private func refreshMatches() {
        matchingRecordings = Self.filtered(storage.libraryRecordings, hits: storage.search(searchText), segment: segment,
                                           listFilter: listFilter, calendars: selectedCalendarIDs)
        refreshDay()
    }

    /// Search, the menu filters, and the list switch show every matching recording, across days.
    private var showsList: Bool {
        presentation == .list || !searchText.isEmpty || listFilter != nil
    }

    var recordingGroups: [RecordingsDayGroupInput] {
        batchStorage.batches.filter { $0.isRecordingGroup == true }
            .map { RecordingsDayGroupInput(id: $0.id, name: $0.name, recordingIDs: $0.recordingIDs) }
    }

    /// Built once per change of its inputs (`refreshDay`), never per read.
    var currentDay: RecordingsDay { dayCache.day }

    private func refreshDay() {
        dayCache.update(.init(day: selectedDay, recordings: matchingRecordings,
                              events: segment == .all || segment == .meetings ? dayEvents : [],
                              groups: recordingGroups, zoom: zoom))
    }

    /// Unused since LIB-1a; listed in docs/specs/perf/results.md.
    private func rebuildSearchIndex() {
        searchIndex = Dictionary(storage.libraryRecordings.map { ($0.id, $0.searchableText) },
                                 uniquingKeysWith: { first, _ in first })
    }

    private var calendarOptions: [CalendarFilterOption] {
        Recording.calendarFilterOptions(storage.libraryRecordings)
    }

    private var filteredBatches: [TranscriptionBatch] {
        batchStorage.batches.filter { $0.matches(searchText, recordings: storage.recordings) }
    }

    // MARK: - Body

    // Split into three parts: one long modifier chain timed out the type checker on CI.
    var body: some View {
        alerts(lifecycle(pageLayout))
    }

    private var pageLayout: some View {
        GeometryReader { proxy in
            let windowWidth = proxy.size.width + DS.Layout.sidebarWidth
            let inspectorWidth = RecordingsPageLayout.inspectorWidth(windowWidth: windowWidth)
            let compact = RecordingsPageLayout.isCompact(
                columnWidth: RecordingsPageLayout.columnWidth(windowWidth: windowWidth, inspectorOpen: inspectorSelection != nil))
            HStack(spacing: 0) {
                PageScaffold(title: "Recordings", scrolls: false) {
                    headerActions(compact: compact)
                } content: {
                    VStack(alignment: .leading, spacing: DS.Space.md) {
                        filterToolbar(compact: compact)
                        mainContent
                    }
                    .padding(.horizontal, DS.Layout.pagePadding)
                    .padding(.bottom, isSelectionMode ? 0 : DS.Layout.pagePadding)
                }
                .safeAreaInset(edge: .bottom) {
                    if isSelectionMode { selectionBar }
                }
                .frame(minWidth: RecordingsPageLayout.minimumColumnWidth, maxWidth: .infinity)

                if inspectorSelection != nil {
                    Divider()
                    inspectorContent
                        .frame(width: inspectorWidth)
                        .frame(maxHeight: .infinity, alignment: .top)
                        .background(DS.Palette.card)
                        .accessibilityIdentifier("recordings.inspector")
                }
            }
        }
    }

    private func lifecycle(_ content: some View) -> some View {
        content
        .onAppear {
            storage.reloadOtherBuildLibrary()
            batchLoadErrorMessage = batchStorage.loadErrorMessage
            daysWithRecordings = RecordingsWeek.daysWithRecordings(storage.libraryRecordings)
            refreshMatches()
            openRequestedRecordingIfAvailable()
            openRequestedBatchComposerIfAvailable()
        }
        .perfBridgeLibraryHooks(search: { searchText = $0 }, select: { index in
            let rows = matchingRecordings
            guard rows.indices.contains(index) else { return }
            requestInspectorSelection(.recording(rows[index].id, parentBatchID: nil))
        })
        .onChange(of: presentation) { SettingsStorage.shared.recordingsPresentation = presentation }
        .onChange(of: selectedDay) { refreshDay() }
        .onChange(of: zoom) { refreshDay() }
        // One filter per keystroke. A pause before filtering (P-04-1) waits for the owner: `searchDebounce`.
        .task(id: searchText) {
            if let pause = Self.searchDebounce, !searchText.isEmpty {
                try? await Task.sleep(for: pause)
                guard !Task.isCancelled else { return }
            }
            refreshMatches()
        }
        .onChange(of: dayEvents) { refreshDay() }
        .onChange(of: segment) { refreshMatches() }
        .onChange(of: listFilter) { refreshMatches() }
        .onChange(of: selectedCalendarIDs) { refreshMatches() }
        .onChange(of: batchStorage.batches) { refreshMatches() }
        .onDisappear { storage.releaseSearchKeys() }
        .task(id: dayLoadID) { await loadDayEvents() }
        .onChange(of: MainWindowController.shared.requestedRecordingID) {
            openRequestedRecordingIfAvailable()
        }
        // One Int compared instead of two whole arrays per update (LIB-0). It also moves on a change
        // that leaves the rows equal (a refused save restores them); the refresh then finds nothing new.
        .onChange(of: storage.libraryRevision) {
            openRequestedRecordingIfAvailable()
            daysWithRecordings = RecordingsWeek.daysWithRecordings(storage.libraryRecordings)
            refreshMatches()
        }
        .onChange(of: MainWindowController.shared.requestedBatchComposer) {
            openRequestedBatchComposerIfAvailable()
        }
    }

    private func alerts(_ content: some View) -> some View {
        content
        .alert(
            "Transcribe Again?",
            isPresented: Binding(
                get: { recordingToRetranscribe != nil },
                set: { if !$0 { recordingToRetranscribe = nil } }
            )
        ) {
            Button("Transcribe Again") {
                if let recordingToRetranscribe {
                    queueService.enqueue([recordingToRetranscribe.id], action: .transcribe)
                }
                recordingToRetranscribe = nil
            }
            Button("Cancel", role: .cancel) {
                recordingToRetranscribe = nil
            }
        } message: {
            Text("This adds a new transcript version. Earlier transcripts and source captions stay available.")
        }
        .alert(
            "Batches Couldn't Be Loaded",
            isPresented: Binding(
                get: { batchLoadErrorMessage != nil },
                set: { if !$0 { batchLoadErrorMessage = nil } }
            )
        ) {
            Button("OK") { batchLoadErrorMessage = nil }
        } message: {
            Text(batchLoadErrorMessage ?? "Unknown error")
        }
        .alert(
            "Recording Change Failed",
            isPresented: Binding(
                get: { operationErrorMessage != nil },
                set: { if !$0 { operationErrorMessage = nil } }
            )
        ) {
            Button("OK") { operationErrorMessage = nil }
        } message: {
            Text(operationErrorMessage ?? "Unknown error")
        }
        .sheet(item: $pendingDeletion) { deletion in
            RecordingsDeletionSheet(deletion: deletion, recordings: storage.recordings) {
                performDeletion(deletion)
            }
        }
    }


    @ViewBuilder
    private var mainContent: some View {
        if listFilter?.showsBatches == true {
            if batchStorage.batches.isEmpty {
                batchesEmptyState
            } else if filteredBatches.isEmpty {
                noResultsState
            } else {
                batchesCard
            }
        } else if storage.libraryRecordings.isEmpty, dayEvents.isEmpty {
            emptyState
        } else if showsList {
            if let flash { RecordingsFlashRow(flash: flash) { self.flash = nil } }
            if matchingRecordings.isEmpty { noResultsState } else { recordingsCard }
        } else {
            if let flash { RecordingsFlashRow(flash: flash) { self.flash = nil } }
            RecordingsDayView(
                day: currentDay,
                selectedDay: $selectedDay,
                daysWithRecordings: daysWithRecordings,
                zoom: $zoom,
                expandedNotes: $expandedNotes,
                openSelection: inspectorSelection,
                isSelectionMode: isSelectionMode,
                selectedRecordingIDs: selectedRecordingIds,
                actions: dayActions
            ) { recording in
                recordingRow(recording)
            }
        }
    }

    private var dayActions: RecordingsDayActions {
        RecordingsDayActions(
            openRecording: { requestInspectorSelection(.recording($0, parentBatchID: nil)) },
            openEvent: { requestInspectorSelection(.event($0)) },
            openNotes: { requestInspectorSelection(.notes($0)) },
            openGroup: { requestInspectorSelection(.group($0)) },
            attach: { attach($0, to: $1) },
            detachByDrag: { id in
                detach(id)
                requestInspectorSelection(.recording(id, parentBatchID: nil))
                titleFocusRecordingID = id
            },
            toggleSelection: { toggleSelection($0) },
            isReadOnly: { storage.isOtherBuildRecording($0) }
        )
    }

    private var dayLoadID: String {
        let day = Calendar.current.startOfDay(for: selectedDay).timeIntervalSince1970
        return "\(day)-\(browserCalendar.successes)"
    }

    private func loadDayEvents() async {
        let start = Calendar.current.startOfDay(for: selectedDay)
        guard let end = Calendar.current.date(byAdding: .day, value: 1, to: start) else { return }
        // Without calendar access the day still shows the events stored in linked recordings.
        dayEvents = (try? await CalendarConnection.shared.readMeetings(from: start, to: end)) ?? []
    }

    // MARK: - Header

    private func headerActions(compact: Bool) -> some View {
        HStack(spacing: DS.Space.sm) {
            SettingsPageButton(target: .general)
            if listFilter?.showsBatches != true {
                Button {
                    toggleSelectionMode()
                } label: {
                    if compact {
                        Image(systemName: isSelectionMode ? "checkmark.circle" : "checklist")
                    } else {
                        Text(isSelectionMode ? String(localized: "Done") : String(localized: "Select several"))
                    }
                }
                .buttonStyle(.bordered)
                .help(isSelectionMode ? String(localized: "Done") : String(localized: "Select several"))
                .accessibilityLabel(Text(isSelectionMode ? String(localized: "Done") : String(localized: "Select several")))
                .disabled(storage.recordings.isEmpty)
                .accessibilityIdentifier("recordings.selectSeveral")
            }

            Button {
                requestInspectorSelection(.batchComposer)
            } label: {
                Image(systemName: "plus")
            }
            .buttonStyle(.borderedProminent)
            .tint(DS.Palette.accent)
            .keyboardShortcut("b", modifiers: [.command, .shift])
            .help("Add files and links (⇧⌘B)")
            .accessibilityLabel(Text("Add files and links"))
            .accessibilityIdentifier("recordings.addFiles")
        }
    }

    private func openRequestedBatchComposerIfAvailable() {
        let controller = MainWindowController.shared
        guard controller.requestedBatchComposer else { return }
        controller.requestedBatchComposer = false
        requestInspectorSelection(.batchComposer)
    }

    // MARK: - Filter Toolbar

    private func filterToolbar(compact: Bool) -> some View {
        HStack(spacing: DS.Space.md) {
            HStack(spacing: DS.Space.sm) {
                Image(systemName: "magnifyingglass")
                    .foregroundColor(.secondary)
                    .font(DS.Font.body)
                TextField(listFilter?.showsBatches == true ? String(localized: "Search batches") : String(localized: "Search meetings, people and transcripts"),
                          text: $searchText)
                    .textFieldStyle(.plain)
                    .font(DS.Font.body)
                    .accessibilityIdentifier("recordings.search")
                if !searchText.isEmpty {
                    Button {
                        searchText = ""
                    } label: {
                        Image(systemName: "xmark.circle.fill")
                            .foregroundColor(.secondary)
                            .font(DS.Font.callout)
                    }
                    .buttonStyle(.pressScale)
                }
            }
            .padding(.horizontal, DS.Space.md)
            .frame(height: 28)
            .frame(maxWidth: .infinity)
            .background(DS.Palette.box, in: RoundedRectangle(cornerRadius: DS.Radius.field, style: .continuous))

            if listFilter?.showsBatches != true {
                Picker("Calendar or list", selection: $presentation) {
                    ForEach(RecordingsPresentation.allCases) { mode in
                        Text(mode.title).tag(mode)
                    }
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .fixedSize()
                .accessibilityIdentifier("recordings.presentation")
            }

            if listFilter?.showsBatches != true, compact {
                // Narrow column: the four segments become one picker, so nothing is cut off.
                PickerField(label: nil, value: segment.title, identifier: "recordings.filter",
                            menu: {
                                PickerMenuModel(
                                    groups: [PickerMenuGroup(id: "show", rows: RecordingsSegment.allCases.map {
                                        PickerMenuRow(id: $0.rawValue, title: $0.title)
                                    })],
                                    selectedID: segment.rawValue, search: .never)
                            }) { id in
                    if let picked = RecordingsSegment(rawValue: id) { segment = picked }
                }
                .fixedSize()
            } else if listFilter?.showsBatches != true {
                ModeSegments(
                    items: RecordingsSegment.allCases.map { segment in
                        .init(id: segment, title: LocalizedStringKey(segment.titleKey),
                              accessibilityID: "recordings.filter.\(segment.rawValue)")
                    },
                    selection: $segment,
                    accessibilityLabel: "Show"
                )
                .fixedSize()
            }

            filterMenu
        }
    }

    /// Has translation, YouTube, Batches and the calendars: reachable, but out of the way.
    private var filterMenu: some View {
        Menu {
            ForEach(RecordingTypeFilter.menuCases, id: \.self) { filter in
                Toggle(filter.menuTitle, isOn: Binding(
                    get: { listFilter == filter },
                    set: { listFilter = $0 ? filter : nil }
                ))
            }
            if !calendarOptions.isEmpty || !selectedCalendarIDs.isEmpty {
                Divider()
                Button {
                    selectedCalendarIDs = []
                } label: {
                    Label("All calendars", systemImage: selectedCalendarIDs.isEmpty ? "checkmark" : "")
                }
                ForEach(calendarOptions, id: \.id) { option in
                    Toggle(option.title, isOn: Binding(
                        get: { selectedCalendarIDs.contains(option.id) },
                        set: { isOn in
                            if isOn { selectedCalendarIDs.insert(option.id) } else { selectedCalendarIDs.remove(option.id) }
                        }
                    ))
                }
            }
        } label: {
            Image(systemName: listFilter == nil && selectedCalendarIDs.isEmpty
                ? "line.3.horizontal.decrease.circle" : "line.3.horizontal.decrease.circle.fill")
        }
        .menuStyle(.borderlessButton)
        .fixedSize()
        .help("More filters")
        .accessibilityLabel(Text("More filters"))
        .accessibilityIdentifier("recordings.filter.more")
    }

    // MARK: - Lists

    func recordingRow(_ recording: Recording, partTitle: String? = nil, groupName: String? = nil) -> some View {
        RecordingRowView(
            recording: recording,
            onOpen: {
                if isSelectionMode {
                    toggleSelection(recording.id)
                } else {
                    requestInspectorSelection(.recording(recording.id, parentBatchID: nil))
                }
            },
            onTranscribe: { transcribe(recording) },
            onDelete: { requestDelete([recording.id]) },
            onProcessRecovery: recording.status == .needsRecovery
                ? { resolveRecovery(recording, action: .processNow) }
                : nil,
            onSaveRecoveryAudio: recording.status == .needsRecovery
                ? { resolveRecovery(recording, action: .saveAudioOnly) }
                : nil,
            isSelectionMode: isSelectionMode,
            isSelected: selectedRecordingIds.contains(recording.id),
            onToggleSelection: { toggleSelection(recording.id) },
            isOpenInDetail: inspectorSelection?.marksRow(recording.id, isSelectionMode: isSelectionMode) ?? false,
            partTitle: partTitle,
            groupName: groupName
        )
        .contextMenu { recordingContextMenu(for: recording) }
    }

    private var recordingsCard: some View {
        ScrollView {
            LazyVStack(spacing: 0) {
                // Search and filters keep every match as its own row; otherwise a group is one row.
                let rows = RecordingsListRow.rows(
                    recordings: matchingRecordings, groups: recordingGroups,
                    flat: !searchText.isEmpty || listFilter != nil || segment != .all || !selectedCalendarIDs.isEmpty)
                ForEach(Array(rows.enumerated()), id: \.element.id) { index, row in
                    switch row {
                    case let .recording(recording, groupName):
                        recordingRow(recording, groupName: groupName)
                    case let .group(group, parts):
                        groupRows(group, parts)
                    }
                    if index < rows.count - 1 {
                        Divider()
                            .padding(.horizontal, 16)
                    }
                }
            }
        }
        .background(DS.Palette.cardFill)
        .clipShape(RoundedRectangle(cornerRadius: DS.Radius.card, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: DS.Radius.card, style: .continuous)
                .strokeBorder(DS.Palette.cardBorder, lineWidth: 1)
        )
    }

    @ViewBuilder
    private func groupRows(_ group: RecordingsDayGroupInput, _ parts: [Recording]) -> some View {
        let partIDs = Set(parts.map(\.id))
        let isExpanded = expandedGroups.contains(group.id)
        RecordingGroupRowView(
            name: group.name,
            parts: parts,
            isExpanded: isExpanded,
            onToggleExpanded: {
                withAnimation(reduceMotion ? nil : DS.Motion.easeOut(0.18)) {
                    if isExpanded { expandedGroups.remove(group.id) } else { expandedGroups.insert(group.id) }
                }
            },
            onOpen: {
                if isSelectionMode { toggleSelection(of: partIDs) } else { requestInspectorSelection(.group(group.id)) }
            },
            isOpenInDetail: !isSelectionMode && inspectorSelection == .group(group.id),
            selectedCount: isSelectionMode ? selectedRecordingIds.intersection(partIDs).count : nil,
            onToggleSelection: { toggleSelection(of: partIDs) }
        )
        if isExpanded {
            ForEach(Array(parts.enumerated()), id: \.element.id) { index, part in
                Divider().padding(.leading, 44).padding(.trailing, 16)
                recordingRow(part, partTitle: String(localized: "Part \(index + 1)")).padding(.leading, 28)
            }
        }
    }

    private var batchesCard: some View {
        ScrollView {
            LazyVStack(spacing: 0) {
                ForEach(Array(filteredBatches.enumerated()), id: \.element.id) { index, batch in
                    Button {
                        requestInspectorSelection(batch.isRecordingGroup == true ? .group(batch.id) : .batch(batch.id))
                    } label: {
                        HStack(spacing: 12) {
                            Image(systemName: "square.stack.3d.up.fill")
                                .foregroundStyle(Color.accentColor)
                                .frame(width: 32, height: 32)
                                .background(Color.accentColor.opacity(0.1), in: RoundedRectangle(cornerRadius: 8))
                            VStack(alignment: .leading, spacing: 3) {
                                Text(batch.name).font(.headline).foregroundStyle(.primary)
                                Text(batch.description.isEmpty ? String(localized: "No description") : batch
                                    .description)
                                    .lineLimit(1)
                                    .foregroundStyle(.secondary)
                            }
                            Spacer()
                            VStack(alignment: .trailing, spacing: 3) {
                                Text("\(batch.recordingIDs.count) recordings")
                                Text(batch.status(in: storage.recordings).rawValue)
                            }
                            .font(.caption)
                            .foregroundStyle(.secondary)
                        }
                        .padding(.horizontal, 16)
                        .padding(.vertical, 12)
                        .background(inspectorSelection == .batch(batch.id) || inspectorSelection == .group(batch.id)
                            ? DS.Palette.tint : Color.clear)
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.pressScale)
                    if index < filteredBatches.count - 1 { Divider().padding(.horizontal, 16) }
                }
            }
        }
        .background(DS.Palette.cardFill)
        .clipShape(RoundedRectangle(cornerRadius: DS.Radius.card, style: .continuous))
        .overlay {
            RoundedRectangle(cornerRadius: DS.Radius.card, style: .continuous)
                .strokeBorder(DS.Palette.cardBorder, lineWidth: 1)
        }
    }

    // MARK: - Inspector

    func requestInspectorSelection(_ next: RecordingsInspectorSelection?) {
        guard next != inspectorSelection else { return }
        guard trimNavigationGuard?() ?? true else { return }
        trimNavigationGuard = nil
        flash = nil
        inspectorSelection = next
    }

    @ViewBuilder
    private var inspectorContent: some View {
        switch inspectorSelection {
        case let .recording(id, parentBatchID):
            if let recording = storage.libraryRecordings.first(where: { $0.id == id }) {
                RecordingDetailView(
                    recording: recording,
                    parentBatchName: parentBatchID.flatMap { id in
                        batchStorage.batches.first(where: { $0.id == id })?.name
                    },
                    onBack: parentBatchID == nil ? nil : {
                        requestInspectorSelection(inspectorSelection?.backDestination)
                    },
                    onClose: { requestInspectorSelection(nil) },
                    onNavigationGuardChanged: { trimNavigationGuard = $0 },
                    calendarActions: recordingCalendarActions(for: recording),
                    focusesTitle: titleFocusRecordingID == recording.id
                )
                .id(recording.id)
            }
        case let .batch(id):
            if let batch = batchStorage.batches.first(where: { $0.id == id }) {
                TranscriptionBatchInspectorView(
                    batch: batch,
                    onOpenRecording: { recordingID in
                        requestInspectorSelection(.recording(recordingID, parentBatchID: id))
                    },
                    onClose: { requestInspectorSelection(nil) }
                )
            }
        case .batchComposer:
            NewTranscriptionBatchPanel(
                recordings: storage.recordings,
                onCreated: { batchID in
                    requestInspectorSelection(.batch(batchID))
                },
                onClose: { requestInspectorSelection(nil) }
            )
        case let .event(key):
            eventInspector(key: key)
        case let .notes(key):
            notesInspector(key: key)
        case let .group(id):
            groupInspector(id: id)
        case .selection:
            selectionInspector
        case nil:
            EmptyView()
        }
    }

    private func openRequestedRecordingIfAvailable() {
        let controller = MainWindowController.shared
        guard let id = controller.requestedRecordingID,
              let recording = storage.recordings.first(where: { $0.id == id })
        else { return }

        // A deep link opens the recording on its own day, highlighted.
        searchText = ""
        listFilter = nil
        selectedDay = recording.createdAt
        requestInspectorSelection(.recording(recording.id, parentBatchID: nil))
        controller.requestedRecordingID = nil
    }

    // MARK: - Context Menu

    @ViewBuilder
    private func recordingContextMenu(for recording: Recording) -> some View {
        if storage.isOtherBuildRecording(recording.id) {
            // Read-only here: only copying, and a line that says why the rest is missing.
            Text("Recorded in the other Diduny build. Open it there to change it.")
            if let text = recording.displayTranscriptText {
                Button("Copy Text") {
                    ClipboardService.shared.copy(text: text, behavior: recording.type.clipboardCopyBehavior)
                }
            }
        } else {
            localRecordingContextMenu(for: recording)
        }
    }

    @ViewBuilder
    private func localRecordingContextMenu(for recording: Recording) -> some View {
        if recording.status == .needsRecovery {
            Button("Process Now") {
                resolveRecovery(recording, action: .processNow)
            }
            Button("Save Audio Only") {
                resolveRecovery(recording, action: .saveAudioOnly)
            }
            Button("Discard Recovery", role: .destructive) {
                resolveRecovery(recording, action: .discard)
            }
            Divider()
        }

        Button(recording.remoteSource == nil ? "Transcribe" : "Transcribe Again…") {
            transcribe(recording)
        }
        .disabled(recording.status == .processing || recording.status.isInProgressCapture)

        if let text = recording.displayTranscriptText {
            Divider()
            Button("Copy Text") {
                ClipboardService.shared.copy(text: text, behavior: recording.type.clipboardCopyBehavior)
            }
        }

        Divider()

        Button("Delete…", role: .destructive) {
            requestDelete([recording.id])
        }
    }

    func transcribe(_ recording: Recording) {
        guard RecordingTrimNavigation.shared.requestLeave() else { return }
        if recording.remoteSource != nil,
           !(recording.transcriptionText?.isEmpty ?? true)
        {
            recordingToRetranscribe = recording
        } else {
            queueService.enqueue([recording.id], action: .transcribe)
        }
    }

    func resolveRecovery(
        _ recording: Recording,
        action: MeetingRecoveryService.RecoveryAction
    ) {
        Task { @MainActor in
            let outcome = await MeetingRecoveryService.shared.resolve(
                recordingID: recording.id,
                action: action
            )
            if outcome == .failed, action != .discard {
                DictationOverlayController.shared.showInfo(
                    message: String(localized: "Could not recover meeting audio"),
                    duration: 3
                )
            }
        }
    }

    // MARK: - Empty States

    private var emptyState: some View {
        EmptyState(
            icon: "waveform.circle",
            title: "No Recordings Yet",
            message: "Start a meeting with Option Command M, or add files and links with the plus button."
        )
    }

    private var noResultsState: some View {
        EmptyState(icon: "magnifyingglass", title: "No Results")
    }

    private var batchesEmptyState: some View {
        EmptyState(
            icon: "square.stack.3d.up",
            title: "No Batches Yet",
            message: "Create a batch to group related recordings and transcripts."
        )
    }
}

extension RecordingsSegment {
    /// Localization key for `ModeSegments`.
    var titleKey: String {
        switch self {
        case .all: "All"
        case .meetings: "Meetings"
        case .notes: "Dictations"
        case .filesAndLinks: "Files and links"
        }
    }
}

/// Widths of the Recordings page (redesign B, iteration 3 and Roman's 2026-11-10 notes). Pure, so it is tested.
enum RecordingsPageLayout {
    /// The day column never gets narrower than this.
    static let minimumColumnWidth: CGFloat = 340

    /// Outer width of the day column: the wide reading width plus the page insets. It does not grow past this.
    static let timelineOuterMax = DS.Layout.wideColumnMaxWidth + DS.Layout.pagePadding * 2

    /// 400 below a 1280 window, 480 above, 560 from 1700. Wider than the day column's cap, the inspector takes the rest.
    static func inspectorWidth(windowWidth: CGFloat) -> CGFloat {
        let minimum: CGFloat = windowWidth >= 1700 ? 560 : windowWidth >= 1280 ? 480 : 400
        let remainder = windowWidth - DS.Layout.sidebarWidth - timelineOuterMax - 1
        return max(minimum, remainder)
    }

    /// The page column beside the sidebar and, when open, the inspector and its divider.
    static func columnWidth(windowWidth: CGFloat, inspectorOpen: Bool) -> CGFloat {
        windowWidth - DS.Layout.sidebarWidth - (inspectorOpen ? inspectorWidth(windowWidth: windowWidth) + 1 : 0)
    }

    /// Below this, "Select several" becomes an icon with a tooltip and the segments become one picker.
    static func isCompact(columnWidth: CGFloat) -> Bool { columnWidth < 640 }
}
