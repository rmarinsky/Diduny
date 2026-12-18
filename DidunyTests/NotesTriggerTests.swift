@testable import Diduny
import Foundation
import Testing

/// IDLE-11: automatic notes look for work on events (library change, transcript completed, settings,
/// retry due) instead of every 60 s.
@MainActor
@Suite(.serialized)
struct NotesTriggerTests {
    private struct Rig {
        let service: NotesService
        let library: RecordingsLibraryStorage
        let scheduler: ManualScheduler
        let folder: URL
    }

    private func rig(failures: AutomaticNotesFailures? = nil) throws -> Rig {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("NotesTrigger-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let library = RecordingsLibraryStorage(baseDirectory: folder, batchStorage: try TranscriptionBatchStorage(baseDirectory: folder))
        let scheduler = ManualScheduler()
        let suite = UserDefaults(suiteName: "NotesTrigger-\(UUID().uuidString)")!
        let service = NotesService(library: library, store: NotesStore(directory: folder), scheduler: scheduler,
                                   failures: failures ?? AutomaticNotesFailures(defaults: suite))
        return Rig(service: service, library: library, scheduler: scheduler, folder: folder)
    }

    /// The change callback hops to the main queue; let it run.
    private func drainMain() async throws {
        for _ in 0 ..< 5 { try await Task.sleep(for: .milliseconds(10)) }
    }

    private func addRecording(_ library: RecordingsLibraryStorage) -> UUID? {
        library.saveRecording(audioData: Data("RIFF....WAVEfmt ".utf8), type: .meeting, duration: 42, forceSave: true)
    }

    @Test func noLibraryChangeMeansNoScan() async throws {
        let rig = try rig()
        rig.service.start()
        #expect(rig.service.scanCount == 1)
        try await drainMain()
        rig.scheduler.advance(by: 600)
        #expect(rig.service.scanCount == 1)
        #expect(rig.scheduler.pendingCount == 0)
    }

    @Test func aLibraryChangeScansWithinSixtySeconds() async throws {
        let rig = try rig()
        rig.service.start()
        let id = try #require(addRecording(rig.library))
        rig.library.updateRecording(id: id, status: .transcribed, text: "We agreed.")
        try await drainMain()
        #expect(rig.scheduler.pendingCount == 1)
        rig.scheduler.advance(by: 59)
        #expect(rig.service.scanCount == 1)
        rig.scheduler.advance(by: 1)
        #expect(rig.service.scanCount == 2)
    }

    @Test func aSettingsChangeBringsAWaitingScanForward() async throws {
        let rig = try rig()
        rig.service.start()
        _ = addRecording(rig.library)
        try await drainMain()
        NotificationCenter.default.post(name: .notesAutomationSettingsChanged, object: nil)
        try await drainMain()
        #expect(rig.scheduler.pendingCount == 1)
        rig.scheduler.advance(by: 2)
        #expect(rig.service.scanCount == 2)
    }

    @Test func manyChangesInAMinuteScanOnce() async throws {
        let rig = try rig()
        rig.service.start()
        for _ in 0 ..< 20 {
            _ = addRecording(rig.library)
            try await drainMain()
        }
        rig.scheduler.advance(by: 60)
        #expect(rig.service.scanCount == 2)
        // Tracking is registered again after the scan.
        _ = addRecording(rig.library)
        try await drainMain()
        rig.scheduler.advance(by: 60)
        #expect(rig.service.scanCount == 3)
    }

    @Test func transcriptCompletedScansAtOnce() throws {
        let rig = try rig()
        rig.service.start()
        NotificationCenter.default.post(name: .recordingTranscriptCompleted, object: rig.library)
        #expect(rig.service.scanCount == 2)
    }

    @Test func aFailureSchedulesTheRetryAtItsDueTime() throws {
        let suite = UserDefaults(suiteName: "NotesTrigger-\(UUID().uuidString)")!
        let failures = AutomaticNotesFailures(defaults: suite)
        failures.record(UUID())
        let rig = try rig(failures: failures)
        rig.service.start()
        #expect(rig.service.scanCount == 1)
        rig.scheduler.advance(by: 298)
        #expect(rig.service.scanCount == 1)
        rig.scheduler.advance(by: 4)
        #expect(rig.service.scanCount == 2)
    }

    @Test func settingsChangeScansWithinTwoSeconds() throws {
        let rig = try rig()
        rig.service.start()
        NotificationCenter.default.post(name: .notesAutomationSettingsChanged, object: nil)
        rig.scheduler.advance(by: 1.9)
        #expect(rig.service.scanCount == 1)
        rig.scheduler.advance(by: 0.1)
        #expect(rig.service.scanCount == 2)
    }
}
