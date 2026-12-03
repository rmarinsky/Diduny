import Foundation

/// A row of the List. A group made with "Group" is one row with its parts under it.
enum RecordingsListRow: Equatable, Identifiable {
    /// `groupName` is set only in a searched or filtered list, where the parts of a group stay single rows.
    case recording(Recording, groupName: String?)
    /// Parts in time order: "Part 1" is the first.
    case group(RecordingsDayGroupInput, parts: [Recording])

    var id: String {
        switch self {
        case let .recording(recording, _): recording.id.uuidString
        case let .group(group, _): "group:" + group.id.uuidString
        }
    }

    /// `recordings` keeps its order. The group row stands where its first part was.
    /// `flat` (search or a filter is on): every recording is its own row, so a match is never hidden in a group.
    static func rows(recordings: [Recording], groups: [RecordingsDayGroupInput], flat: Bool) -> [Self] {
        var groupOf: [UUID: RecordingsDayGroupInput] = [:]
        for group in groups {
            for id in group.recordingIDs where groupOf[id] == nil { groupOf[id] = group }
        }
        if flat { return recordings.map { .recording($0, groupName: groupOf[$0.id]?.name) } }
        let parts = Dictionary(grouping: recordings.filter { groupOf[$0.id] != nil }) { groupOf[$0.id]!.id }
            .mapValues { $0.sorted { $0.createdAt < $1.createdAt } }
        return recordings.compactMap { recording in
            guard let group = groupOf[recording.id] else { return .recording(recording, groupName: nil) }
            guard let parts = parts[group.id], parts.first?.id == recording.id else { return nil }
            return .group(group, parts: parts)
        }
    }
}

/// What the group button does with the selected recordings. A recording is in one group at most.
enum RecordingsGroupAction: Equatable {
    /// No selected recording is in a group.
    case create
    /// Every selected recording is in this one group.
    case show(UUID)
    /// Some are in this one group; `adding` are in no group.
    case add(to: UUID, adding: [UUID])
    /// The selection has recordings of two or more groups. Groups are not merged.
    case differentGroups

    static func make(selected: [UUID], groups: [RecordingsDayGroupInput]) -> Self {
        let touched = groups.filter { group in selected.contains { group.recordingIDs.contains($0) } }
        guard let group = touched.first else { return .create }
        guard touched.count == 1 else { return .differentGroups }
        let loose = selected.filter { !group.recordingIDs.contains($0) }
        return loose.isEmpty ? .show(group.id) : .add(to: group.id, adding: loose)
    }
}

enum RecordingsGroupName {
    /// The calendar meeting title when a part has one; otherwise the type, date and start time of the first part.
    static func defaultName(for parts: [Recording], locale: Locale = .current, timeZone: TimeZone = .current) -> String {
        if let title = parts.compactMap(\.calendarMeeting?.title).first { return title }
        guard let first = parts.min(by: { $0.createdAt < $1.createdAt }) else { return "" }
        let style = Date.FormatStyle(locale: locale, timeZone: timeZone)
        return [first.libraryDisplayName,
                first.createdAt.formatted(style.day().month(.abbreviated)),
                first.createdAt.formatted(style.hour().minute())].joined(separator: ", ")
    }
}
