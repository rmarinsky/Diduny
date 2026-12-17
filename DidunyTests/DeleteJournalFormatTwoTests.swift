@testable import Diduny
import XCTest

/// LIB-5: the delete journal of format 2 holds only the deleted rows and the order, under new file names; an
/// older build finds no journal of its own in the folder and deletes nothing of a pending delete.
@MainActor
final class DeleteJournalFormatTwoTests: XCTestCase {
    private var root: URL!

    override func setUp() async throws {
        try await super.setUp()
        root = FileManager.default.temporaryDirectory.appendingPathComponent("DeleteJournalFormatTwo-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    }

    override func tearDown() async throws {
        try? FileManager.default.removeItem(at: root)
        try await super.tearDown()
    }

    private func storage(_ dir: URL, hook: ((DeletionStep) -> DeletionHookAction)? = nil) throws -> RecordingsLibraryStorage {
        let storage = RecordingsLibraryStorage(baseDirectory: dir, batchStorage: try TranscriptionBatchStorage(baseDirectory: dir),
                                               audioCompressor: { $0 }, deletionStepHook: hook)
        storage.flushPendingWrites()
        return storage
    }

    private func fixture(_ name: String, rows: Int = 200) throws -> URL {
        let dir = root.appendingPathComponent(name)
        try LibraryFixture.write(into: dir, recordings: rows, seed: 9)
        _ = try storage(dir)
        return dir
    }

    private func url(_ dir: URL, _ name: String) -> URL { dir.appendingPathComponent(name) }
    private func exists(_ url: URL) -> Bool { FileManager.default.fileExists(atPath: url.path) }

    private func audioURL(_ dir: URL, _ row: Recording) -> URL {
        dir.appendingPathComponent("Recordings").appendingPathComponent(row.audioFileName)
    }

    private func crash(_ dir: URL, deleting ids: [UUID], at step: DeletionStep) throws {
        let first = try storage(dir) { $0 == step ? .crash : .proceed }
        first.deleteRecordings(Set(ids))
        first.flushPendingWrites()
    }

    private func journal(_ dir: URL) throws -> RecordingDeletionRecovery {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        return try decoder.decode(RecordingDeletionRecovery.self, from: Data(contentsOf: url(dir, "recordings_delete_recovery.v2.json")))
    }

    // MARK: - File names and content

    func test_aDeleteWritesOnlyFormatTwoFilesAndRemovesThem() throws {
        let dir = try fixture("names")
        let library = try storage(dir)
        let target = library.recordings[4]
        var seen: [String: Set<String>] = [:]
        let watched = try storage(dir) { step in
            let names = (try? FileManager.default.contentsOfDirectory(atPath: dir.path)) ?? []
            seen["\(step)"] = Set(names.filter { $0.hasPrefix("recordings_delete") })
            return .proceed
        }
        XCTAssertTrue(watched.deleteRecordings([target.id]))
        XCTAssertEqual(seen["recoveryWritten"], ["recordings_delete_recovery.v2.json"])
        XCTAssertEqual(seen["commitWritten"], ["recordings_delete_recovery.v2.json", "recordings_delete_cleanup.v2.json",
                                               "recordings_delete_commit.v2.json"])
        let left = try FileManager.default.contentsOfDirectory(atPath: dir.path).filter { $0.hasPrefix("recordings_delete") }
        XCTAssertEqual(left, [], "no journal file is left after a delete")
        XCTAssertFalse(watched.recordings.contains { $0.id == target.id })
        XCTAssertFalse(exists(audioURL(dir, target)))
        _ = library
    }

    func test_formatTwoJournalHoldsOnlyTheDeletedRowsAndTheOrder() throws {
        let dir = try fixture("content")
        let before = try storage(dir).recordings
        let targets = [before[2], before[30]]
        try crash(dir, deleting: targets.map(\.id), at: .rowsSynced)
        let recovery = try journal(dir)
        XCTAssertEqual(recovery.format, 2)
        XCTAssertEqual(recovery.recordings, [])
        XCTAssertEqual((recovery.deletedRecordings ?? []).sorted { $0.id.uuidString < $1.id.uuidString },
                       targets.sorted { $0.id.uuidString < $1.id.uuidString })
        XCTAssertEqual(recovery.orderedIDs, before.map(\.id))
        XCTAssertNotNil(recovery.batches)
        XCTAssertEqual(recovery.stagedFiles.count, 2)
    }

    /// Spec 5: one row deleted out of 3 000.
    func test_v2JournalIsSmall() throws {
        let dir = root.appendingPathComponent("small")
        try LibraryFixture.write(into: dir, recordings: 3000, seed: 3)
        let library = try storage(dir)
        let target = library.recordings[100]
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        let rowSize = try encoder.encode(target).count
        let formatOneSize = try encoder.encode(RecordingDeletionRecovery(recordings: library.recordings, stagedFiles: [])).count
        var recoverySize = 0, commitSize = 0
        let watched = try storage(dir) { step in
            func size(_ name: String) -> Int {
                ((try? FileManager.default.attributesOfItem(atPath: dir.appendingPathComponent(name).path))?[.size] as? Int) ?? 0
            }
            if step == .recoveryWritten { recoverySize = size("recordings_delete_recovery.v2.json") }
            if step == .commitWritten { commitSize = size("recordings_delete_commit.v2.json") }
            return .proceed
        }
        XCTAssertTrue(watched.deleteRecordings([target.id]))
        print("LIB-5 journal bytes: format 1 recovery (whole library) \(formatOneSize), format 2 recovery \(recoverySize), "
            + "format 2 commit \(commitSize), deleted row \(rowSize), rows \(library.recordings.count)")
        XCTAssertGreaterThan(recoverySize, 0)
        XCTAssertLessThan(recoverySize, 50_000 + rowSize + 40 * 3000)
        XCTAssertGreaterThan(commitSize, 0)
        XCTAssertLessThan(commitSize, 5_000)
    }

    // MARK: - Older builds

    /// After a stop at any format 2 step, an older build finds no journal of its own, shows every row that is not
    /// being deleted and deletes no staged file; the new build then ends as the crash matrix says.
    func test_oldBuildSeesNoJournal_andDeletesNothing() throws {
        let template = try fixture("old-template")
        let library = try storage(template)
        let targets = Array(library.recordings.prefix(3).map(\.id))
        let steps: [DeletionStep] = [.recoveryWritten, .fileStaged(0), .fileStaged(2), .cleanupWritten, .rowsSynced, .batchesUpdated,
                                     .commitWritten, .commitCleanupWritten, .recoveryRemoved, .stagedRemoved]
        for (index, step) in steps.enumerated() {
            let dir = root.appendingPathComponent("old-\(index)")
            try FileManager.default.copyItem(at: template, to: dir)
            let before = try storage(dir).recordings
            let kept = before.filter { !targets.contains($0.id) }
            try crash(dir, deleting: targets, at: step)
            let stagedBefore = stagedFiles(in: dir)

            XCTAssertTrue(LegacyDeletionJournal.allowsMutations(in: dir), "\(step)")
            let legacy = try LegacyDeletionJournal.launch(in: dir)
            XCTAssertFalse(legacy.foundJournal, "\(step)")
            let legacyIDs = Set(try XCTUnwrap(legacy.rows, "\(step)").map(\.id))
            XCTAssertTrue(Set(kept.map(\.id)).isSubset(of: legacyIDs), "\(step): every row outside the delete shows")
            XCTAssertEqual(stagedFiles(in: dir), stagedBefore, "\(step): the older build deleted no staged file")

            let relaunched = try storage(dir)
            let present = targets.filter { id in relaunched.recordings.contains { $0.id == id } }
            let expected = DeleteJournalCrashMatrixTests.expected(step)
            switch expected {
            case .allRestored:
                XCTAssertEqual(relaunched.recordings, before, "\(step)")
            case .allDeleted:
                XCTAssertEqual(present, [], "\(step)")
                XCTAssertEqual(relaunched.recordings, kept, "\(step)")
            }
            XCTAssertTrue(RecordingsLibraryStorage.allowsMutations(in: dir), "\(step)")
        }
    }

    private func stagedFiles(in dir: URL) -> Set<String> {
        Set(["Recordings", "InProgressRecordings"].flatMap { folder -> [String] in
            let url = dir.appendingPathComponent(folder)
            return ((try? FileManager.default.contentsOfDirectory(atPath: url.path)) ?? [])
                .filter { $0.contains(".deleting-") }.map { "\(folder)/\($0)" }
        })
    }

    // MARK: - Recovery rules

    /// An older build deleted another row (format 1 journal) while a format 2 delete was pending: both come back.
    func test_v1AndV2BothPending_recoverInOrder() throws {
        let dir = try fixture("both")
        let before = try storage(dir).recordings
        let first = before[5], second = before[40]
        try crash(dir, deleting: [first.id], at: .rowsSynced)

        // The older build's delete of `second`, stopped after its rows were written.
        let database = LibraryDatabase(url: url(dir, LibraryDatabase.fileName))
        let rowsNow = try database.load().recordings
        XCTAssertFalse(rowsNow.contains { $0.id == first.id })
        let audio = audioURL(dir, second)
        let staged = dir.appendingPathComponent("Recordings").appendingPathComponent(".\(second.audioFileName).deleting-\(UUID().uuidString)")
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        try encoder.encode(RecordingDeletionRecovery(
            recordings: rowsNow, batches: try TranscriptionBatchStorage(baseDirectory: dir).batches,
            stagedFiles: [RecordingDeletionStagedFile(originalPath: audio.path, stagedPath: staged.path)]
        )).write(to: url(dir, "recordings_delete_recovery.json"), options: .atomic)
        try FileManager.default.moveItem(at: audio, to: staged)
        try database.sync(rowsNow.filter { $0.id != second.id })
        database.close()

        let relaunched = try storage(dir)
        XCTAssertEqual(relaunched.recordings, before)
        XCTAssertTrue(exists(audio))
        XCTAssertTrue(exists(audioURL(dir, first)))
        XCTAssertFalse(exists(url(dir, "recordings_delete_recovery.json")))
        XCTAssertFalse(exists(url(dir, "recordings_delete_recovery.v2.json")))
        XCTAssertTrue(RecordingsLibraryStorage.allowsMutations(in: dir))
    }

    /// A row an older build added after the journal was written goes on top; the deleted rows return to their place.
    func test_rowAddedAfterJournal_staysOnTop() throws {
        let dir = try fixture("added")
        let before = try storage(dir).recordings
        let targets = [before[0], before[9], before[150]]
        try crash(dir, deleting: targets.map(\.id), at: .batchesUpdated)

        let database = LibraryDatabase(url: url(dir, LibraryDatabase.fileName))
        let rowsNow = try database.load().recordings
        let createdAt = Date(timeIntervalSince1970: 1_900_000_000)
        let added = Recording(id: UUID(), createdAt: createdAt, endedAt: createdAt.addingTimeInterval(3), type: .voice,
                              audioFileName: "added.m4a", durationSeconds: 3, fileSizeBytes: 0, status: .transcribed,
                              transcriptionText: "added later", processedAt: createdAt.addingTimeInterval(5), sourceDevice: nil,
                              translationTargetLanguageCode: nil, transcriptSegments: nil)
        try Data().write(to: dir.appendingPathComponent("Recordings").appendingPathComponent("added.m4a"))
        try database.sync([added] + rowsNow)
        database.close()

        let relaunched = try storage(dir)
        XCTAssertEqual(relaunched.recordings.map(\.id), [added.id] + before.map(\.id))
        XCTAssertEqual(Array(relaunched.recordings.dropFirst()), before)
    }

    /// Without the library index the journal is kept and the library is not loaded (never only the deleted rows).
    func test_noDatabase_keepsJournalAndDoesNotLoad() throws {
        let dir = try fixture("nodb")
        let before = try storage(dir).recordings
        try crash(dir, deleting: [before[1].id], at: .rowsSynced)
        for name in try FileManager.default.contentsOfDirectory(atPath: dir.path) where name.hasPrefix(LibraryDatabase.fileName) {
            try FileManager.default.removeItem(at: url(dir, name))
        }
        let staged = stagedFiles(in: dir)
        XCTAssertFalse(staged.isEmpty)

        let relaunched = try storage(dir)
        XCTAssertFalse(relaunched.hasLoadedLibrary)
        XCTAssertEqual(relaunched.recordings, [])
        XCTAssertTrue(exists(url(dir, "recordings_delete_recovery.v2.json")))
        XCTAssertEqual(stagedFiles(in: dir), staged, "staged audio stays until the journal can be applied")
        XCTAssertFalse(RecordingsLibraryStorage.allowsMutations(in: dir))
    }

    /// A rollback inside the app marks the format 2 journal and removes it; the old names are never written.
    func test_inProcessRollbackUsesOnlyFormatTwoNames() throws {
        let dir = try fixture("rollback")
        var failNext = false
        let library = RecordingsLibraryStorage(baseDirectory: dir, batchStorage: try TranscriptionBatchStorage(baseDirectory: dir),
                                               metadataWriteFails: { defer { failNext = false }; return failNext },
                                               audioCompressor: { $0 })
        library.flushPendingWrites()
        let before = library.recordings
        failNext = true
        XCTAssertFalse(library.deleteRecordings([before[3].id]))
        XCTAssertEqual(library.recordings, before)
        XCTAssertTrue(exists(audioURL(dir, before[3])))
        let left = try FileManager.default.contentsOfDirectory(atPath: dir.path).filter { $0.hasPrefix("recordings_delete") }
        // The cleanup list of the stopped delete may stay (its staged paths no longer exist), as before LIB-5.
        XCTAssertTrue(Set(left).isSubset(of: ["recordings_delete_cleanup.v2.json"]), "\(left)")
        XCTAssertTrue(RecordingsLibraryStorage.allowsMutations(in: dir))
        XCTAssertTrue(library.deleteRecordings([before[3].id]))
    }
}
