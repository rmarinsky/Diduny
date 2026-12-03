import AppKit
@testable import Diduny
import SwiftUI
import Testing

@Suite("Recording groups in the List")
@MainActor
struct RecordingsGroupsTests {
    private let kyiv = TimeZone(identifier: "Europe/Kyiv")!

    private func at(_ hour: Int, _ minute: Int) -> Date {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = kyiv
        return calendar.date(from: DateComponents(year: 2026, month: 12, day: 3, hour: hour, minute: minute))!
    }

    private func voice(_ hour: Int, _ minute: Int) -> Recording {
        Recording(id: UUID(), createdAt: at(hour, minute), type: .voice, audioFileName: "a.wav",
                  durationSeconds: 60, fileSizeBytes: 1, status: .transcribed, transcriptionText: "text", sourceDevice: nil)
    }

    private func group(_ name: String, _ members: [Recording]) -> RecordingsDayGroupInput {
        RecordingsDayGroupInput(id: UUID(), name: name, recordingIDs: members.map(\.id))
    }

    // MARK: Presentation

    @Test func presentationIsRememberedAndStartsAsCalendar() throws {
        let name = "RecordingsGroupsTests.\(UUID().uuidString)"
        let defaults = try #require(UserDefaults(suiteName: name))
        defer { defaults.removePersistentDomain(forName: name) }
        #expect(SettingsStorage(defaults: defaults).recordingsPresentation == .calendar)

        SettingsStorage(defaults: defaults).recordingsPresentation = .list
        #expect(SettingsStorage(defaults: defaults).recordingsPresentation == .list)
    }

    // MARK: List rows

    @Test func groupIsOneRowAtItsFirstPartAndPartsAreNotRepeated() {
        let new = voice(13, 20), third = voice(13, 4), second = voice(12, 50), first = voice(12, 49)
        let old = voice(9, 0)
        let made = group("Campaign", [second, third, first])
        // The List is newest first.
        let rows = RecordingsListRow.rows(recordings: [new, third, second, first, old], groups: [made], flat: false)

        #expect(rows == [.recording(new, groupName: nil),
                         .group(made, parts: [first, second, third]),
                         .recording(old, groupName: nil)])
    }

    @Test func searchedOrFilteredListKeepsEveryMatchAsItsOwnRowWithTheGroupName() {
        let loose = voice(13, 20), second = voice(12, 50), first = voice(12, 49)
        let made = group("Campaign", [first, second])
        // The search matched one part of the group and a loose recording.
        let rows = RecordingsListRow.rows(recordings: [loose, second], groups: [made], flat: true)

        #expect(rows == [.recording(loose, groupName: nil), .recording(second, groupName: "Campaign")])
    }

    // MARK: Selection to button

    @Test func groupButtonFollowsTheSelection() {
        let a = voice(10, 0), b = voice(10, 1), c = voice(10, 2), d = voice(10, 3), e = voice(10, 4)
        let one = group("One", [a, b]), two = group("Two", [c])
        let groups = [one, two]

        #expect(RecordingsGroupAction.make(selected: [d.id, e.id], groups: groups) == .create)
        #expect(RecordingsGroupAction.make(selected: [a.id, b.id], groups: groups) == .show(one.id))
        #expect(RecordingsGroupAction.make(selected: [a.id], groups: groups) == .show(one.id))
        #expect(RecordingsGroupAction.make(selected: [a.id, d.id, e.id], groups: groups) == .add(to: one.id, adding: [d.id, e.id]))
        #expect(RecordingsGroupAction.make(selected: [a.id, c.id], groups: groups) == .differentGroups)
        #expect(RecordingsGroupAction.make(selected: [a.id, c.id, d.id], groups: groups) == .differentGroups)
    }

    // MARK: Default name

    @Test func defaultNameIsTypeDateAndStartTimeOfTheFirstPart() {
        let later = voice(13, 4), first = voice(12, 49)
        let name = RecordingsGroupName.defaultName(for: [later, first], locale: Locale(identifier: "uk_UA"), timeZone: kyiv)
        #expect(name == "\(first.libraryDisplayName), 3 груд., 12:49")
    }

    @Test func defaultNameKeepsTheCalendarMeetingTitle() {
        var linked = voice(13, 4)
        linked.calendarMeeting = CalendarMeeting(id: "e", calendarID: "work", title: "Standup", start: at(13, 0), end: at(13, 30))
        #expect(RecordingsGroupName.defaultName(for: [voice(12, 49), linked]) == "Standup")
    }

    // MARK: Storage

    @Test func addingToAGroupAndRenamingItChangeOnlyThatGroup() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent("RecordingsGroupsTests-\(UUID())")
        defer { try? FileManager.default.removeItem(at: directory) }
        let a = UUID(), b = UUID(), c = UUID(), d = UUID()
        let store = try TranscriptionBatchStorage(baseDirectory: directory)
        let batch = try store.create(name: "Files", recordingIDs: [a, c])
        let other = try store.createRecordingGroup(name: "Other", recordingIDs: [d])
        let made = try store.createRecordingGroup(name: "Voice", recordingIDs: [a, b])

        try store.addToRecordingGroup([c, b, d], groupID: made.id)
        try store.update(batchID: made.id, name: "  Campaign  ", description: "")
        #expect(throws: TranscriptionBatchStorage.StorageError.self) {
            try store.addToRecordingGroup([c], groupID: batch.id) // a batch is not a group
        }

        let reloaded = try TranscriptionBatchStorage(baseDirectory: directory)
        let saved = try #require(reloaded.batches.first { $0.id == made.id })
        #expect(saved.name == "Campaign")
        #expect(saved.isRecordingGroup == true)
        #expect(saved.recordingIDs == [a, b, c], "Parts are kept, the new one is last, a part of another group stays there")
        #expect(reloaded.batches.first { $0.id == other.id }?.recordingIDs == [d])
        #expect(reloaded.batches.first { $0.id == batch.id }?.recordingIDs == [a, c], "A batch keeps its recordings")

        // Undo of "Add to group" puts the earlier parts back; nothing else changes.
        try reloaded.replaceRecordingIDs(made.recordingIDs, in: made.id)
        #expect(reloaded.batches.first { $0.id == made.id }?.recordingIDs == [a, b])
        #expect(reloaded.batches.count == 3)
    }

    // MARK: Save next to Copy

    /// "Transcribe again", "Translate", "Copy" and "Save…" fit the narrowest inspector: in one line,
    /// or in two when the labels are long (Ukrainian).
    @Test(arguments: ["en", "uk"]) func fourResultButtonsFitTheNarrowestInspector(_ language: String) {
        let view = RecordingResultView(recording: voice(12, 49), onTranscribeAgain: {}, onSave: { _ in }, onError: { _ in })
            .environment(\.locale, Locale(identifier: language))
        // 16 pt of inspector padding on each side.
        let room = RecordingsPageLayout.inspectorWidth(windowWidth: 1000) - 32
        #expect(room == 368)
        let size = NSHostingController(rootView: view).sizeThatFits(in: CGSize(width: room, height: 10000))
        #expect(size.width <= room, "\(language): the buttons need \(size.width) pt of \(room)")
        // In the 480 pt inspector (window from 1280 pt) all four stand in one line.
        let wide = NSHostingController(rootView: view).sizeThatFits(in: CGSize(width: 448, height: 10000))
        let oneLine = NSHostingController(rootView: view).sizeThatFits(in: CGSize(width: 2000, height: 10000))
        #expect(wide.height == oneLine.height, "\(language): two lines at 448 pt")
    }
}
