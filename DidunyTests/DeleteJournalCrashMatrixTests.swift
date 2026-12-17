@testable import Diduny
import XCTest

/// LIB-5 safety net: a delete that stops at any step (a simulated process death: no rollback runs) ends, after a
/// relaunch on the same folder, either all deleted (A) or all restored (B), never half; every other row is
/// unchanged and keeps its order, and the library accepts changes again. The letter per step is today's.
@MainActor
final class DeleteJournalCrashMatrixTests: XCTestCase {
    private var root: URL!
    private static var template: URL?

    enum Shape: String, CaseIterable {
        case oneRow, fiveRowsWithBatchMembers, tenRowsLikeRetentionPrune, inProgressRow
    }

    enum Outcome: String { case allDeleted = "A", allRestored = "B" }

    /// Today's letter per step (spec 3.3): before the commit file every step restores, from it on every step deletes.
    static func expected(_ step: DeletionStep) -> Outcome {
        switch step {
        case .recoveryWritten, .fileStaged, .cleanupWritten, .rowsSynced, .batchesUpdated: .allRestored
        case .commitWritten, .commitCleanupWritten, .recoveryRemoved, .stagedRemoved, .commitRemoved: .allDeleted
        }
    }

    override func setUp() async throws {
        try await super.setUp()
        root = FileManager.default.temporaryDirectory.appendingPathComponent("DeleteJournalCrashMatrix-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    }

    override func tearDown() async throws {
        try? FileManager.default.removeItem(at: root)
        try await super.tearDown()
    }

    // MARK: - Fixture

    /// 200 rows (meetings with transcripts and history, voice notes), 10 batches; every row has its audio file.
    private func templateFolder() throws -> URL {
        if let template = Self.template, FileManager.default.fileExists(atPath: template.path) { return template }
        let template = FileManager.default.temporaryDirectory.appendingPathComponent("DeleteJournalCrashMatrix-template-\(UUID().uuidString)")
        try LibraryFixture.write(into: template, recordings: 200, seed: 5)
        Self.template = template
        return template
    }

    override class func tearDown() {
        if let template { try? FileManager.default.removeItem(at: template) }
        template = nil
        super.tearDown()
    }

    private func storage(_ dir: URL, hook: ((DeletionStep) -> DeletionHookAction)? = nil) throws -> RecordingsLibraryStorage {
        RecordingsLibraryStorage(baseDirectory: dir, batchStorage: try TranscriptionBatchStorage(baseDirectory: dir),
                                 audioCompressor: { $0 }, deletionStepHook: hook)
    }

    private struct Case {
        let dir: URL
        let targets: [UUID]
        let stagedOriginals: [URL]
    }

    /// A fresh copy of the fixture with the shape's extra files, relaunched once so every row is as a load leaves it.
    private func prepare(_ shape: Shape, name: String) throws -> Case {
        let dir = root.appendingPathComponent(name)
        try FileManager.default.copyItem(at: try templateFolder(), to: dir)
        var setup = try storage(dir)
        let rows = setup.recordings
        let batches = try TranscriptionBatchStorage(baseDirectory: dir).batches
        let recordingsDir = dir.appendingPathComponent("Recordings")
        var targets: [UUID]
        switch shape {
        case .oneRow:
            targets = [rows[3].id]
            try Data("tracks".utf8).write(to: recordingsDir.appendingPathComponent("\(rows[3].id.uuidString).tracks.wav"))
        case .fiveRowsWithBatchMembers:
            let members = Array(try XCTUnwrap(batches.first { !$0.recordingIDs.isEmpty }).recordingIDs.prefix(2))
            targets = members + Array(rows.map(\.id).filter { !members.contains($0) }.dropFirst(10).prefix(3))
            try Data("tracks".utf8).write(to: recordingsDir.appendingPathComponent("\(targets[2].uuidString).tracks.wav"))
        case .tenRowsLikeRetentionPrune:
            targets = Array(rows.suffix(10).map(\.id))
        case .inProgressRow:
            let id = UUID()
            XCTAssertEqual(setup.beginMeetingRecording(id: id, type: .meeting), id)
            let folder = dir.appendingPathComponent("InProgressRecordings").appendingPathComponent(id.uuidString)
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            try Data("chunk".utf8).write(to: folder.appendingPathComponent("chunk_001.wav"))
            targets = [id]
        }
        setup.flushPendingWrites()
        // Relaunch: a live row becomes "needs recovery" and is saved; the next load reads it as it is.
        setup = try storage(dir)
        setup.flushPendingWrites()
        let loaded = setup.recordings
        var originals: [URL] = []
        for id in targets {
            let row = try XCTUnwrap(loaded.first { $0.id == id })
            if row.hasAttachedAudio {
                let audio = recordingsDir.appendingPathComponent(row.audioFileName)
                if FileManager.default.fileExists(atPath: audio.path) { originals.append(audio) }
            }
            if let tracks = setup.tracksFileURL(for: id) { originals.append(tracks) }
            if row.status.isInProgressCapture {
                let folder = dir.appendingPathComponent("InProgressRecordings").appendingPathComponent(id.uuidString)
                if FileManager.default.fileExists(atPath: folder.path) { originals.append(folder) }
            }
        }
        return Case(dir: dir, targets: targets, stagedOriginals: originals)
    }

    @discardableResult
    private func delete(_ shape: Shape, ids: [UUID], in storage: RecordingsLibraryStorage) -> Bool {
        switch shape {
        case .inProgressRow:
            let row = storage.recordings.first { $0.id == ids[0] }!
            return storage.deleteCancelledInProgressRecording(row)
        case .oneRow, .fiveRowsWithBatchMembers, .tenRowsLikeRetentionPrune:
            return storage.deleteRecordings(Set(ids))
        }
    }

    private func steps(stagedFiles: Int) -> [DeletionStep] {
        [.recoveryWritten] + (0 ..< stagedFiles).map { DeletionStep.fileStaged($0) }
            + [.cleanupWritten, .rowsSynced, .batchesUpdated, .commitWritten, .commitCleanupWritten, .recoveryRemoved,
               .stagedRemoved, .commitRemoved]
    }

    // MARK: - Matrix

    func test_crashAtEveryStepEndsAllDeletedOrAllRestored() throws {
        var table: [String] = []
        for shape in Shape.allCases {
            let probe = try prepare(shape, name: "\(shape.rawValue)-probe")
            XCTAssertFalse(probe.stagedOriginals.isEmpty, "\(shape): the delete stages files")
            for (index, step) in steps(stagedFiles: probe.stagedOriginals.count).enumerated() {
                let label = "\(shape.rawValue) @ \(step)"
                let item = try prepare(shape, name: "\(shape.rawValue)-\(index)")
                let outcome = try crash(item, shape: shape, at: step, label: label)
                table.append("\(label): \(outcome?.rawValue ?? "half")")
                XCTAssertEqual(outcome, Self.expected(step), label)
            }
        }
        print("DeleteJournalCrashMatrix\n" + table.joined(separator: "\n"))
    }

    /// Runs the delete with a crash at `step`, relaunches and checks the end state; nil when it is neither A nor B.
    private func crash(_ item: Case, shape: Shape, at step: DeletionStep, label: String) throws -> Outcome? {
        var fired = false
        let first = try storage(item.dir) { current in
            guard current == step else { return .proceed }
            fired = true
            return .crash
        }
        let before = first.recordings
        let batchesBefore = try TranscriptionBatchStorage(baseDirectory: item.dir).batches
        let targets = Set(item.targets)
        delete(shape, ids: item.targets, in: first)
        first.flushPendingWrites()
        XCTAssertTrue(fired, "\(label): the step was reached")

        // Relaunch.
        let batches = try TranscriptionBatchStorage(baseDirectory: item.dir)
        let relaunched = RecordingsLibraryStorage(baseDirectory: item.dir, batchStorage: batches, audioCompressor: { $0 })
        relaunched.flushPendingWrites()
        XCTAssertTrue(RecordingsLibraryStorage.allowsMutations(in: item.dir), "\(label): no pending journal blocks changes")
        XCTAssertEqual(relaunched.recordings.filter { !targets.contains($0.id) }, before.filter { !targets.contains($0.id) },
                       "\(label): other rows unchanged and in order")

        let present = item.targets.filter { id in relaunched.recordings.contains { $0.id == id } }
        let database = LibraryDatabase(url: item.dir.appendingPathComponent(LibraryDatabase.fileName))
        defer { database.close() }
        let stored = try database.load().recordings
        if present.count == item.targets.count {
            XCTAssertEqual(relaunched.recordings, before, "\(label): restored rows equal and in their place")
            XCTAssertEqual(stored.map(\.id), before.map(\.id), "\(label): the index holds every row again")
            for original in item.stagedOriginals {
                XCTAssertTrue(FileManager.default.fileExists(atPath: original.path), "\(label): \(original.lastPathComponent) back")
            }
            XCTAssertEqual(batches.batches, batchesBefore, "\(label): batches as before")
            return .allRestored
        }
        guard present.isEmpty else { return nil }
        XCTAssertFalse(stored.contains { targets.contains($0.id) }, "\(label): the index has no deleted row")
        for original in item.stagedOriginals {
            XCTAssertFalse(FileManager.default.fileExists(atPath: original.path), "\(label): \(original.lastPathComponent) gone")
        }
        let leftovers = stagedLeftovers(in: item.dir)
        if !leftovers.isEmpty {
            let listed = Set(try cleanupLists(in: item.dir))
            XCTAssertTrue(leftovers.allSatisfy { listed.contains($0) }, "\(label): staged files left are listed for cleanup")
        }
        XCTAssertFalse(batches.batches.contains { !targets.isDisjoint(with: $0.recordingIDs) }, "\(label): no batch refers to a deleted row")
        if shape != .inProgressRow {
            let archived = Set(relaunched.archivedUsageStats.map(\.id))
            XCTAssertTrue(targets.isSubset(of: archived), "\(label): the numbers stay in the usage archive")
        }
        return .allDeleted
    }

    private func stagedLeftovers(in dir: URL) -> [String] {
        ["Recordings", "InProgressRecordings"].flatMap { folder -> [String] in
            let url = dir.appendingPathComponent(folder)
            let names = (try? FileManager.default.contentsOfDirectory(atPath: url.path)) ?? []
            return names.filter { $0.hasPrefix(".") && $0.contains(".deleting-") }.map { url.appendingPathComponent($0).path }
        }
    }

    /// Every cleanup list in the folder (any file name starting with `recordings_delete_cleanup`).
    private func cleanupLists(in dir: URL) throws -> [String] {
        let names = try FileManager.default.contentsOfDirectory(atPath: dir.path).filter { $0.hasPrefix("recordings_delete_cleanup") }
        return try names.flatMap { name in
            try JSONDecoder().decode([String].self, from: Data(contentsOf: dir.appendingPathComponent(name)))
        }
    }

    // MARK: - Old journal format

    /// A journal in today's format for a delete stopped mid-way (row gone from the index, audio staged) restores it.
    func test_formatOneJournalRecovers() throws {
        let dir = root.appendingPathComponent("format1")
        try FileManager.default.copyItem(at: try templateFolder(), to: dir)
        let setup = try storage(dir)
        setup.flushPendingWrites()
        let before = setup.recordings
        let batchesBefore = try TranscriptionBatchStorage(baseDirectory: dir).batches
        let target = before[7]
        let audio = dir.appendingPathComponent("Recordings").appendingPathComponent(target.audioFileName)
        let staged = dir.appendingPathComponent("Recordings").appendingPathComponent(".\(target.audioFileName).deleting-\(UUID().uuidString)")
        let journal = RecordingDeletionRecovery(recordings: before, batches: batchesBefore,
                                                stagedFiles: [RecordingDeletionStagedFile(originalPath: audio.path, stagedPath: staged.path)])
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        try encoder.encode(journal).write(to: dir.appendingPathComponent("recordings_delete_recovery.json"), options: .atomic)
        try FileManager.default.moveItem(at: audio, to: staged)
        let database = LibraryDatabase(url: dir.appendingPathComponent(LibraryDatabase.fileName))
        try database.sync(before.filter { $0.id != target.id })
        database.close()

        let relaunched = try storage(dir)
        relaunched.flushPendingWrites()

        XCTAssertEqual(relaunched.recordings, before)
        XCTAssertTrue(FileManager.default.fileExists(atPath: audio.path))
        XCTAssertFalse(FileManager.default.fileExists(atPath: staged.path))
        XCTAssertFalse(FileManager.default.fileExists(atPath: dir.appendingPathComponent("recordings_delete_recovery.json").path))
        XCTAssertTrue(RecordingsLibraryStorage.allowsMutations(in: dir))
    }
}
