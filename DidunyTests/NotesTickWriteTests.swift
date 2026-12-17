@testable import Diduny
import Foundation
import Testing

/// NOTE-1 part B: checkbox ticks through a debounced writer, behind `perfDebouncedNoteWrites` (off by default).
@MainActor
@Suite(.serialized)
struct NotesTickWriteTests {
    final class Disk: @unchecked Sendable {
        private let lock = NSLock()
        private var writes: [Data] = []
        var fail = false
        var written: [Data] { lock.withLock { writes } }
        var fileSystem: DebouncedFileSystem {
            DebouncedFileSystem(
                write: { [self] data, url in
                    if lock.withLock({ fail }) { throw CocoaError(.fileWriteNoPermission) }
                    try DebouncedFileSystem.live.write(data, url)
                    lock.withLock { writes.append(data) }
                },
                remove: DebouncedFileSystem.live.remove
            )
        }
    }

    private static func item(_ task: String) -> RecordingNote.ActionItem {
        RecordingNote.ActionItem(owner: "A", task: task, deadline: "", time: "")
    }

    private static func decode(_ data: Data) throws -> [RecordingNote] {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        return try decoder.decode([RecordingNote].self, from: data)
    }

    private static func reloaded(_ dir: URL) -> NotesStore { NotesStore(directory: dir, debouncedTicks: false) }

    @Test func flagOff_tickIsOnDiskWhenSetDoneReturns() throws {
        let dir = try NotesStoreCharacterizationTests.folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let item = Self.item("Ship")
        let note = NotesStoreCharacterizationTests.note(items: [item])
        let store = NotesStore(directory: dir, debouncedTicks: false)
        try store.save(note)
        store.setDone(true, item: item.id, in: note.id)
        #expect(Self.reloaded(dir).note(for: note.recordingID)?.actionItems.first?.done == true)
    }

    @Test func flagReadFromSettings() throws {
        let key = SettingsStorage.PerfFlagKey.debouncedNoteWrites
        let saved = UserDefaults.standard.object(forKey: key)
        defer { if let saved { UserDefaults.standard.set(saved, forKey: key) } else { UserDefaults.standard.removeObject(forKey: key) } }
        let dir = try NotesStoreCharacterizationTests.folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let item = Self.item("Ship")
        let note = NotesStoreCharacterizationTests.note(items: [item])
        try Self.reloaded(dir).save(note)

        UserDefaults.standard.removeObject(forKey: key)
        let off = NotesStore(directory: dir, tickScheduler: ManualScheduler())
        off.setDone(true, item: item.id, in: note.id)
        #expect(Self.reloaded(dir).note(for: note.recordingID)?.actionItems.first?.done == true, "default: written at once")

        SettingsStorage.shared.perfDebouncedNoteWrites = true
        let on = NotesStore(directory: dir, tickScheduler: ManualScheduler())
        on.setDone(false, item: item.id, in: note.id)
        #expect(on.note(for: note.recordingID)?.actionItems.first?.done == false)
        #expect(Self.reloaded(dir).note(for: note.recordingID)?.actionItems.first?.done == true, "flag on: waits")
        try on.flushPendingTicks()
        #expect(Self.reloaded(dir).note(for: note.recordingID)?.actionItems.first?.done == false)
    }

    @Test func tenTicksInOneSecond_writeOnce() throws {
        let dir = try NotesStoreCharacterizationTests.folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let items = (0 ..< 10).map { Self.item("task \($0)") }
        let note = NotesStoreCharacterizationTests.note(items: items)
        try Self.reloaded(dir).save(note)
        let scheduler = ManualScheduler(), disk = Disk()
        let store = NotesStore(directory: dir, debouncedTicks: true, tickScheduler: scheduler, tickFileSystem: disk.fileSystem)
        for item in items {
            store.setDone(true, item: item.id, in: note.id)
            scheduler.advance(by: 0.04)
        }
        #expect(disk.written.isEmpty)
        #expect(store.note(for: note.recordingID)?.actionItems.allSatisfy(\.done) == true, "every tick shows at once")
        scheduler.advance(by: 0.5)
        try store.flushPendingTicks() // waits for the writer's queue
        #expect(disk.written.count == 1)
        let onDisk = try Self.decode(try #require(disk.written.last))
        #expect(onDisk.first?.actionItems.allSatisfy(\.done) == true)
        #expect(Self.reloaded(dir).notes == store.notes)
    }

    @Test func appendAfterTick_flushesTickFirst() throws {
        let dir = try NotesStoreCharacterizationTests.folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let item = Self.item("Ship")
        let note = NotesStoreCharacterizationTests.note(items: [item])
        try Self.reloaded(dir).save(note)
        let scheduler = ManualScheduler(), disk = Disk()
        let store = NotesStore(directory: dir, debouncedTicks: true, tickScheduler: scheduler, tickFileSystem: disk.fileSystem)
        store.setDone(true, item: item.id, in: note.id)
        let addition = RecordingNote.Addition(text: "More", addedAt: Date(timeIntervalSince1970: 1_800_000_100), author: "Claude")
        try store.append(addition, to: note.recordingID)
        #expect(disk.written.count == 1, "the tick was written first")
        #expect(try Self.decode(disk.written[0]).first?.actionItems.first?.done == true)
        #expect(try Self.decode(disk.written[0]).first?.additions == nil)
        let reloaded = Self.reloaded(dir).note(for: note.recordingID)
        #expect(reloaded?.actionItems.first?.done == true)
        #expect(reloaded?.additions?.count == 1)
    }

    @Test func failedTickWrite_revertsMemoryAndSetsError() async throws {
        let dir = try NotesStoreCharacterizationTests.folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let item = Self.item("Ship")
        let note = NotesStoreCharacterizationTests.note(items: [item])
        try Self.reloaded(dir).save(note)
        let scheduler = ManualScheduler(), disk = Disk()
        disk.fail = true
        let store = NotesStore(directory: dir, debouncedTicks: true, tickScheduler: scheduler, tickFileSystem: disk.fileSystem)
        store.setDone(true, item: item.id, in: note.id)
        #expect(store.note(for: note.recordingID)?.actionItems.first?.done == true)
        scheduler.advance(by: 0.5)
        for _ in 0 ..< 200 where store.lastError == nil { try await Task.sleep(for: .milliseconds(10)) }
        #expect(store.lastError != nil)
        #expect(store.note(for: note.recordingID)?.actionItems.first?.done == false, "the checkbox snaps back")
        #expect(Self.reloaded(dir).note(for: note.recordingID)?.actionItems.first?.done == false)

        // The next tick that is written clears the error.
        disk.fail = false
        store.setDone(true, item: item.id, in: note.id)
        scheduler.advance(by: 0.5)
        for _ in 0 ..< 200 where store.lastError != nil { try await Task.sleep(for: .milliseconds(10)) }
        #expect(store.lastError == nil)
        #expect(Self.reloaded(dir).note(for: note.recordingID)?.actionItems.first?.done == true)
    }

    @Test func failedFlushBeforeSave_keepsTheSaveOut() throws {
        let dir = try NotesStoreCharacterizationTests.folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let item = Self.item("Ship")
        let note = NotesStoreCharacterizationTests.note(items: [item])
        try Self.reloaded(dir).save(note)
        let disk = Disk()
        disk.fail = true
        let store = NotesStore(directory: dir, debouncedTicks: true, tickScheduler: ManualScheduler(), tickFileSystem: disk.fileSystem)
        store.setDone(true, item: item.id, in: note.id)
        let other = NotesStoreCharacterizationTests.note()
        #expect(throws: (any Error).self) { try store.save(other) }
        #expect(store.lastError != nil)
        #expect(store.note(for: other.recordingID) == nil)
        #expect(store.note(for: note.recordingID)?.actionItems.first?.done == false)
        #expect(Self.reloaded(dir).notes.count == 1)
    }

    @Test func crashBeforeFlush_losesOnlyThatTick() throws {
        let dir = try NotesStoreCharacterizationTests.folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let first = Self.item("one"), second = Self.item("two")
        let note = NotesStoreCharacterizationTests.note(items: [first, second])
        let keep = NotesStoreCharacterizationTests.note()
        let seed = Self.reloaded(dir)
        try seed.save(note)
        try seed.save(keep)
        let scheduler = ManualScheduler()
        let store = NotesStore(directory: dir, debouncedTicks: true, tickScheduler: scheduler)
        store.setDone(true, item: first.id, in: note.id)
        try store.flushPendingTicks()
        store.setDone(true, item: second.id, in: note.id)
        // The app ends here: the timer never fires and nothing flushes.
        let reloaded = Self.reloaded(dir)
        #expect(reloaded.notes.count == 2)
        #expect(reloaded.note(for: keep.recordingID) == keep)
        #expect(reloaded.note(for: note.recordingID)?.actionItems.map(\.done) == [true, false])
    }
}
