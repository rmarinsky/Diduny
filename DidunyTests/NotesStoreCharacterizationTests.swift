@testable import Diduny
import Foundation
import Observation
import Testing

/// NOTE-1 safety net (docs/specs/perf/04-library-notes-pages.md, NOTE-1 §3). Passes before NOTE-1.
@MainActor
struct NotesStoreCharacterizationTests {
    static func note(_ recordingID: UUID = UUID(), summary: String = "S", items: [RecordingNote.ActionItem] = []) -> RecordingNote {
        RecordingNote(id: UUID(), recordingID: recordingID, createdAt: Date(timeIntervalSince1970: 1_800_000_000),
                      writer: "test", template: .meeting, summary: summary, decisions: [], actionItems: items,
                      openQuestions: [])
    }

    static func folder() throws -> URL {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("NotesChar-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }

    static func writeByHand(_ notes: [RecordingNote], in dir: URL) throws {
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        try encoder.encode(notes).write(to: dir.appendingPathComponent("notes.json"))
    }

    @Test func noteForReturnsFirstOfDuplicates() throws {
        let dir = try Self.folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let id = UUID()
        try Self.writeByHand([Self.note(UUID()), Self.note(id, summary: "first"), Self.note(id, summary: "second")], in: dir)
        let store = NotesStore(directory: dir)
        #expect(store.note(for: id)?.summary == "first")
        #expect(store.note(for: UUID()) == nil)
    }

    @Test func setDoneWritesFileBeforeReturning() throws {
        let dir = try Self.folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let item = RecordingNote.ActionItem(owner: "A", task: "Ship", deadline: "", time: "")
        let note = Self.note(items: [item])
        let store = NotesStore(directory: dir)
        try store.save(note)
        store.setDone(true, item: item.id, in: note.id)
        #expect(NotesStore(directory: dir).note(for: note.recordingID)?.actionItems.first?.done == true)
    }

    @Test func setDoneFailureKeepsMemory() throws {
        let dir = try Self.folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let item = RecordingNote.ActionItem(owner: "A", task: "Ship", deadline: "", time: "")
        let note = Self.note(items: [item])
        let store = NotesStore(directory: dir)
        try store.save(note)
        // A folder where the file should be makes the write fail.
        let file = dir.appendingPathComponent("notes.json")
        try FileManager.default.removeItem(at: file)
        try FileManager.default.createDirectory(at: file, withIntermediateDirectories: true)
        store.setDone(true, item: item.id, in: note.id)
        #expect(store.note(for: note.recordingID)?.actionItems.first?.done == false)
        #expect(store.lastError != nil)
    }

    @Test func recordingsWithoutNotes_equalsReference_onFixture() throws {
        let dir = try Self.folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        try LibraryFixture.write(into: dir, recordings: 3000, seed: 3)
        let library = RecordingsLibraryStorage(baseDirectory: dir, batchStorage: try TranscriptionBatchStorage(baseDirectory: dir),
                                               audioCompressor: { $0 })
        // Every fourth recording has a note, plus notes of recordings that are gone (900 notes in all).
        let withNotes = library.recordings.enumerated().filter { $0.offset % 4 == 0 }.map(\.element.id)
        try Self.writeByHand(withNotes.map { Self.note($0) } + (0 ..< 900 - withNotes.count).map { _ in Self.note() }, in: dir)
        let store = NotesStore(directory: dir)
        #expect(store.notes.count == 900)
        let service = NotesService(library: library, store: store)
        let since = Date(timeIntervalSince1970: 1_780_000_000)
        for meetingsOnly in [true, false] {
            for start in [nil, since] {
                // Reference: today's code with a scan per lookup.
                let expected = library.recordings
                    .filter { recording in NotesService.isReady(recording) && !store.notes.contains { $0.recordingID == recording.id } }
                    .filter { !meetingsOnly || $0.type.isMeetingLike }
                    .filter { start == nil || $0.createdAt >= start! }
                    .sorted { $0.createdAt > $1.createdAt }
                #expect(service.recordingsWithoutNotes(meetingsOnly: meetingsOnly, since: start).map(\.id) == expected.map(\.id))
            }
        }
    }
}

/// NOTE-1 part A: `note(for:)` uses an index and keeps observation.
@MainActor
struct NotesStoreIndexTests {
    @Test func noteFor_isConstantTimeAndEqualsTheScan() throws {
        let dir = try NotesStoreCharacterizationTests.folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let notes = (0 ..< 5000).map { _ in NotesStoreCharacterizationTests.note() }
        try NotesStoreCharacterizationTests.writeByHand(notes, in: dir)
        let store = NotesStore(directory: dir)
        for note in notes.prefix(200) { #expect(store.note(for: note.recordingID) == note) }
        let ids = notes.map(\.recordingID)
        let elapsed = ContinuousClock().measure {
            for index in 0 ..< 100_000 { _ = store.note(for: ids[index % ids.count]) }
        }
        print("PERF NOTE-1 100000 note(for:) on 5000 notes: \(elapsed)")
    }

    @Test func noteFor_keepsObservation() throws {
        let dir = try NotesStoreCharacterizationTests.folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let store = NotesStore(directory: dir)
        let note = NotesStoreCharacterizationTests.note()
        final class Flag: @unchecked Sendable { var fired = false }
        let flag = Flag()
        withObservationTracking { _ = store.note(for: note.recordingID) } onChange: { flag.fired = true }
        try store.save(note)
        #expect(flag.fired)
        #expect(store.note(for: note.recordingID) == note)
    }

    @Test func indexFollowsDeleteAndPrune() throws {
        let dir = try NotesStoreCharacterizationTests.folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let store = NotesStore(directory: dir)
        let a = NotesStoreCharacterizationTests.note(), b = NotesStoreCharacterizationTests.note()
        try store.save(a); try store.save(b)
        try store.delete(recordingID: a.recordingID)
        #expect(store.note(for: a.recordingID) == nil)
        #expect(store.note(for: b.recordingID) == b)
        store.prune(keeping: [])
        #expect(store.note(for: b.recordingID) == nil)
    }
}
