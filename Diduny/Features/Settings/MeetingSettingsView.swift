import SwiftUI

/// The three parts of Meetings settings. Calendar is the page you land on from the sidebar.
enum MeetingSettingsTab: String, CaseIterable, Identifiable {
    case calendar
    case busyBlocks
    case recording
    case notes

    var id: String { rawValue }

    var label: LocalizedStringKey {
        switch self {
        case .calendar: "Calendar"
        case .busyBlocks: "Busy blocks"
        case .recording: "Recording"
        case .notes: "Notes"
        }
    }
}

extension EnvironmentValues {
    /// A test watches which Meetings tab is showing. The page does not use this itself.
    @Entry var meetingsTabProbe: ((MeetingSettingsTab) -> Void)?
}

/// Calendar, how a meeting is recorded, and notes. One tab at a time; nothing moves to another page.
struct MeetingSettingsView: View {
    @AppStorage(ModeDefaults.meetingTranscriptModeKey) private var startsInRaw = ModeDefaults.newInstallStartsIn.rawValue
    @State private var tab: MeetingSettingsTab
    @Environment(\.meetingsTabProbe) private var meetingsTabProbe

    /// Opens on the tab a Notes button requested, before the first frame. A later request is applied in `onAppear`.
    init() {
        let initial = MainActor.assumeIsolated { MainWindowController.shared.requestedMeetingsTab ?? .calendar }
        _tab = State(initialValue: initial)
    }

    var body: some View {
        PageScaffold(
            title: "Meetings",
            subtitle: "Calendar, Busy blocks, recording and notes for a meeting.",
            columnMaxWidth: tab == .busyBlocks ? DS.Layout.wideColumnMaxWidth : DS.Layout.columnMaxWidth,
            scrollIdentity: tab,
            pinned: AnyView(tabs)
        ) {
            switch tab {
            case .calendar:
                CalendarSettingsSection()
            case .busyBlocks:
                BusyBlocksSettingsView()
            case .recording:
                recording
            case .notes:
                NotesSettingsView(embedded: true)
            }
        }
        .onAppear(perform: applyRequestedTab)
        .onChange(of: MainWindowController.shared.requestedMeetingsTab) { _, _ in
            applyRequestedTab()
        }
        .onChange(of: tab, initial: true) { _, newValue in
            meetingsTabProbe?(newValue)
            // The example day needs room beside the rules.
            MainWindowController.shared.setWide(newValue == .busyBlocks)
        }
        .onDisappear { MainWindowController.shared.setWide(false) }
    }

    /// Stays under the title while the tab scrolls. `fixedSize` keeps it to the width of the three labels.
    private var tabs: some View {
        Picker("Meetings", selection: $tab) {
            ForEach(MeetingSettingsTab.allCases) { item in
                Text(item.label).tag(item)
            }
        }
        .pickerStyle(.segmented)
        .labelsHidden()
        .fixedSize()
        .padding(.top, DS.Space.md)
        .accessibilityIdentifier("meetings.tabs")
    }

    private var recording: some View {
        VStack(alignment: .leading, spacing: 0) {
            AudioSettingsGroup(title: "Engine") { engineRow }
            AudioSettingsView(embedded: true)
            SpeakerLabelsGroup()
        }
    }

    /// Notes settings, and the buttons that open them, set this before the page appears.
    private func applyRequestedTab() {
        guard let requested = MainWindowController.shared.requestedMeetingsTab else { return }
        tab = requested
        MainWindowController.shared.requestedMeetingsTab = nil
    }

    /// Decision 12: the meeting engine lives in Modes > Meeting; this row shows it and opens it.
    private var engineRow: some View {
        SettingsLineRow(
            title: "Meeting engine",
            caption: "Choose the engine and its details in Modes.",
            kind: .button,
            showsHairline: false
        ) {
            Text(verbatim: startsInTitle).foregroundStyle(DS.Palette.secondary)
            Button("Open Modes") {
                MainWindowController.shared.requestedModesExpander = .meeting
                MainWindowController.shared.showWindow(section: .modes)
            }
            .buttonStyle(.bordered)
        }
    }

    private var startsInTitle: String {
        switch MeetingSegment(rawValue: startsInRaw) ?? ModeDefaults.newInstallStartsIn {
        case .thisMac: String(localized: "Local")
        case .cloud: String(localized: "Cloud")
        case .recordOnly: String(localized: "Record only")
        }
    }
}

#Preview {
    MeetingSettingsView()
        .frame(width: 450, height: 550)
}
