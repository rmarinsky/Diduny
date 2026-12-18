import Foundation
import SQLite3

/// The recordings library index in SQLite (`library.sqlite`), the source of truth that replaced
/// `recordings_metadata.json`.
///
/// One row per recording in `recordings`; the large transcript fields live in `transcripts`, so a
/// title, tag or status change rewrites a few hundred bytes instead of the whole library.
/// `sync` writes only the rows that differ from what this connection last read or wrote.
///
/// Shared with the `diduny` command line tool: depends on the model and SQLite only.
final class LibraryDatabase {
    struct Failure: Error, CustomStringConvertible {
        let description: String
    }

    static let fileName = "library.sqlite"
    /// The JSON snapshot used before SQLite. Imported once, then kept only as a backup.
    static let legacyFileName = "recordings_metadata.json"
    static let legacyBackupFileName = "recordings_metadata.pre-sqlite.json"

    /// Rows written by the last `sync`, for tests and logs.
    struct SyncStats: Equatable {
        var rowWrites = 0
        var transcriptWrites = 0
        var deletes = 0
    }

    let url: URL
    private let readOnly: Bool
    private var db: OpaquePointer?
    /// What the file holds, as this connection last read or wrote it.
    private var persisted: [UUID: Recording] = [:]
    /// Sequence of every id this connection has seen, including rows later deleted, so a
    /// failed delete that restores the snapshot cannot sort the restored row to the top.
    private var sequences: [UUID: Int64] = [:]
    private var lastSequence: Int64 = 0
    private(set) var lastSyncStats = SyncStats()
    /// Rows the last `sync` compared with `persisted` (LIB-4: 1 for a hinted single-row write).
    private(set) var lastRowsCompared = 0
    /// Ids of hinted syncs that threw: the next hinted sync compares them too (LIB-4).
    private var retryIDs: Set<UUID> = []
    /// A full sync threw: the next sync compares everything again, whatever its hint.
    private var needsFullDiff = false
    /// A hint with more ids than this falls back to the full diff.
    static let maxHintedRows = 64

    #if DEBUG
        /// After a hinted sync, compare every row read-only and report rows the hint missed (plan U14). Off under
        /// `--perf-bridge`, so measurements see the release cost.
        nonisolated(unsafe) static var verifiesHintedSyncs = !ProcessInfo.processInfo.arguments.contains("--perf-bridge")
        /// What a failed verification does; tests replace it.
        nonisolated(unsafe) static var hintedSyncMismatch: (Set<UUID>) -> Void = { ids in
            assertionFailure("LibraryDatabase: a hinted sync missed rows: \(ids.map(\.uuidString).sorted())")
        }
    #endif

    /// The rows this connection last read or wrote, by id: what the file holds for this build (LIB-3).
    var currentRows: [UUID: Recording] { persisted }

    init(url: URL, readOnly: Bool = false) {
        self.url = url
        self.readOnly = readOnly
    }

    deinit { close() }

    var fileExists: Bool { FileManager.default.fileExists(atPath: url.path) }

    func close() {
        if let db { sqlite3_close_v2(db) }
        db = nil
    }

    // MARK: - Read

    /// Every row, newest first. Rows that do not decode (written by a newer build) are skipped and
    /// counted; they stay in the file untouched.
    func load() throws -> (recordings: [Recording], skipped: Int) {
        try open()
        let statement = try prepare("""
            SELECT r.seq, r.meta, t.body FROM recordings r
            LEFT JOIN transcripts t ON t.recording_id = r.id
            ORDER BY r.seq DESC
            """)
        defer { sqlite3_finalize(statement) }
        var recordings: [Recording] = []
        var skipped = 0
        var maxSequence: Int64 = 0
        var nextSequences: [UUID: Int64] = [:]
        while true {
            let step = sqlite3_step(statement)
            if step == SQLITE_DONE { break }
            guard step == SQLITE_ROW else { throw failure("read") }
            let seq = sqlite3_column_int64(statement, 0)
            maxSequence = max(maxSequence, seq)
            guard let meta = blob(statement, 1),
                  var recording = try? Self.decoder.decode(Recording.self, from: meta)
            else { skipped += 1; continue }
            if let body = blob(statement, 2) {
                guard let transcript = try? Self.decoder.decode(TranscriptBody.self, from: body) else {
                    skipped += 1; continue
                }
                transcript.apply(to: &recording)
            }
            nextSequences[recording.id] = seq
            recordings.append(recording)
        }
        persisted = Dictionary(recordings.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
        sequences = nextSequences
        lastSequence = maxSequence
        return (recordings, skipped)
    }

    // MARK: - Write

    /// Makes the file hold `snapshot` (newest first): inserts new rows, updates changed ones and
    /// deletes the ones this connection knows that are gone. One transaction; on failure nothing
    /// changes and the next call retries the same difference.
    ///
    /// `changed` (LIB-4): the ids whose rows may differ; only those rows are compared and written. nil = compare
    /// every row. A hint falls back to the full diff when the row count differs from the file's, when an id is
    /// new or gone, when it names more than `maxHintedRows` ids, or after a full sync threw. `snapshotIndex`
    /// gives an id's position in `snapshot` (checked; a wrong or missing position is looked up).
    func sync(_ snapshot: [Recording], changed: Set<UUID>? = nil, snapshotIndex: [UUID: Int] = [:]) throws {
        try open()
        if let changed, !needsFullDiff {
            let ids = changed.union(retryIDs)
            if let rows = hintedRows(snapshot, ids: ids, snapshotIndex: snapshotIndex) {
                do {
                    try syncHinted(rows)
                } catch {
                    retryIDs.formUnion(ids)
                    throw error
                }
                retryIDs.subtract(ids)
                #if DEBUG
                    if Self.verifiesHintedSyncs {
                        let missed = unsyncedIDs(snapshot)
                        if !missed.isEmpty { Self.hintedSyncMismatch(missed) }
                    }
                #endif
                return
            }
        }
        do {
            try syncAll(snapshot)
        } catch {
            needsFullDiff = true
            throw error
        }
        needsFullDiff = false
        retryIDs = []
    }

    /// The hinted rows (oldest first), or nil when the hint cannot be used.
    private func hintedRows(_ snapshot: [Recording], ids: Set<UUID>, snapshotIndex: [UUID: Int]) -> [Recording]? {
        guard ids.count <= Self.maxHintedRows, snapshot.count == persisted.count else { return nil }
        var found: [(position: Int, row: Recording)] = []
        found.reserveCapacity(ids.count)
        for id in ids {
            guard persisted[id] != nil else { return nil }
            let position: Int
            if let hinted = snapshotIndex[id], snapshot.indices.contains(hinted), snapshot[hinted].id == id {
                position = hinted
            } else if let scanned = snapshot.firstIndex(where: { $0.id == id }) {
                position = scanned
            } else {
                return nil
            }
            found.append((position, snapshot[position]))
        }
        // Oldest first, as the full diff writes.
        return found.sorted { $0.position > $1.position }.map(\.row)
    }

    private func syncHinted(_ rows: [Recording]) throws {
        let changed = rows.filter { persisted[$0.id] != $0 }
        lastRowsCompared = rows.count
        guard !changed.isEmpty else {
            lastSyncStats = SyncStats()
            return
        }
        let written = try write(changed: changed, deleted: [])
        for row in rows { persisted[row.id] = row }
        sequences = written.sequences
        lastSequence = written.lastSequence
        lastSyncStats = written.stats
    }

    #if DEBUG
        /// Ids where `snapshot` and what this connection wrote differ (the full comparison, read-only).
        func unsyncedIDs(_ snapshot: [Recording]) -> Set<UUID> {
            var ids = Set<UUID>()
            var seen = Set<UUID>()
            for row in snapshot where seen.insert(row.id).inserted {
                if persisted[row.id] != row { ids.insert(row.id) }
            }
            for id in persisted.keys where !seen.contains(id) { ids.insert(id) }
            return ids
        }
    #endif

    private func syncAll(_ snapshot: [Recording]) throws {
        let current = Dictionary(snapshot.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
        let deleted = persisted.keys.filter { current[$0] == nil }
        // Oldest first, so a newer row gets a higher sequence and loads before it.
        let changed = snapshot.reversed().filter { persisted[$0.id] != $0 }
        lastRowsCompared = snapshot.count
        guard !changed.isEmpty || !deleted.isEmpty else {
            lastSyncStats = SyncStats()
            return
        }
        let written = try write(changed: changed, deleted: deleted)
        persisted = current
        sequences = written.sequences
        lastSequence = written.lastSequence
        lastSyncStats = written.stats
    }

    /// One transaction: upserts `changed` (oldest first) and deletes `deleted`. Changes no property.
    private func write(changed: [Recording], deleted: [UUID]) throws
        -> (stats: SyncStats, sequences: [UUID: Int64], lastSequence: Int64)
    {
        var stats = SyncStats()
        try exec("BEGIN IMMEDIATE")
        var sequence = lastSequence
        var nextSequences = sequences
        do {
            let upsert = try prepare("""
                INSERT INTO recordings (id, seq, created_at, type, status, audio_file_name, meta)
                VALUES (?, ?, ?, ?, ?, ?, ?)
                ON CONFLICT(id) DO UPDATE SET created_at = excluded.created_at, type = excluded.type,
                    status = excluded.status, audio_file_name = excluded.audio_file_name, meta = excluded.meta
                """)
            defer { sqlite3_finalize(upsert) }
            let putTranscript = try prepare("INSERT OR REPLACE INTO transcripts (recording_id, body) VALUES (?, ?)")
            defer { sqlite3_finalize(putTranscript) }
            let dropTranscript = try prepare("DELETE FROM transcripts WHERE recording_id = ?")
            defer { sqlite3_finalize(dropTranscript) }
            let dropRow = try prepare("DELETE FROM recordings WHERE id = ?")
            defer { sqlite3_finalize(dropRow) }

            for recording in changed {
                let old = persisted[recording.id]
                let id = recording.id.uuidString
                if old.map(Self.withoutTranscript) != Self.withoutTranscript(recording) {
                    let rowSequence: Int64
                    if let kept = nextSequences[recording.id] {
                        rowSequence = kept
                        sequence = max(sequence, kept)
                    } else {
                        sequence += 1
                        rowSequence = sequence
                        nextSequences[recording.id] = rowSequence
                    }
                    try run(upsert, [
                        .text(id), .int(rowSequence), .double(recording.createdAt.timeIntervalSince1970),
                        .text(recording.type.rawValue), .text(recording.status.rawValue),
                        .text(recording.audioFileName),
                        .blob(Self.encoder.encode(Self.withoutTranscript(recording))),
                    ])
                    stats.rowWrites += 1
                }
                let body = TranscriptBody(recording)
                let oldBody = old.map(TranscriptBody.init)
                if oldBody != body, !(oldBody == nil && body.isEmpty) {
                    if body.isEmpty {
                        try run(dropTranscript, [.text(id)])
                    } else {
                        try run(putTranscript, [.text(id), .blob(Self.encoder.encode(body))])
                    }
                    stats.transcriptWrites += 1
                }
            }
            for id in deleted {
                try run(dropTranscript, [.text(id.uuidString)])
                try run(dropRow, [.text(id.uuidString)])
                stats.deletes += 1
            }
            try exec("COMMIT")
        } catch {
            _ = try? exec("ROLLBACK")
            throw error
        }
        return (stats, nextSequences, sequence)
    }

    /// Writes a recovered library and gives every row a sequence from its place in `snapshot` (newest
    /// first). A crash recovery opens a new connection that does not know the deleted rows' sequences, so
    /// `sync` alone would put them above every surviving row.
    func restore(_ snapshot: [Recording]) throws {
        try sync(snapshot)
        try exec("BEGIN IMMEDIATE")
        var restored: [UUID: Int64] = [:]
        var maxSequence = Int64(snapshot.count)
        do {
            let setSequence = try prepare("UPDATE recordings SET seq = ? WHERE id = ?")
            defer { sqlite3_finalize(setSequence) }
            for (index, recording) in snapshot.enumerated() {
                let sequence = Int64(snapshot.count - index)
                try run(setSequence, [.int(sequence), .text(recording.id.uuidString)])
                restored[recording.id] = sequence
            }
            // Rows this build cannot read keep their sequences; a new row must still go above them.
            let highest = try prepare("SELECT MAX(seq) FROM recordings")
            defer { sqlite3_finalize(highest) }
            if sqlite3_step(highest) == SQLITE_ROW { maxSequence = max(maxSequence, sqlite3_column_int64(highest, 0)) }
            try exec("COMMIT")
        } catch {
            _ = try? exec("ROLLBACK")
            throw error
        }
        sequences = restored
        lastSequence = maxSequence
    }

    // MARK: - Folders

    /// A library folder as last read: rows that do not decode are counted, not thrown.
    struct LibrarySnapshot: Equatable {
        var recordings: [Recording]
        var skipped: Int
    }

    /// Reads a library folder without changing it: `library.sqlite` when present, else the legacy
    /// JSON. Rows that do not decode are skipped. nil when the folder holds neither.
    static func readLibrary(in directory: URL) throws -> LibrarySnapshot? {
        let databaseURL = directory.appendingPathComponent(fileName)
        if FileManager.default.fileExists(atPath: databaseURL.path) {
            let database = LibraryDatabase(url: databaseURL, readOnly: true)
            defer { database.close() }
            let loaded = try database.load()
            return LibrarySnapshot(recordings: loaded.recordings, skipped: loaded.skipped)
        }
        let legacyURL = directory.appendingPathComponent(legacyFileName)
        guard FileManager.default.fileExists(atPath: legacyURL.path) else { return nil }
        let rows = try decoder.decode([LenientRecording].self, from: Data(contentsOf: legacyURL))
        let recordings = rows.compactMap(\.recording)
        return LibrarySnapshot(recordings: recordings, skipped: rows.count - recordings.count)
    }

    static func readRecordings(in directory: URL) throws -> [Recording]? {
        try readLibrary(in: directory)?.recordings
    }

    /// For the CLI: every row, or a throw when a row does not decode (a newer app wrote it).
    static func readCompleteRecordings(in directory: URL) throws -> [Recording] {
        guard let snapshot = try readLibrary(in: directory) else {
            throw Failure(description: "no library")
        }
        guard snapshot.skipped == 0 else {
            throw Failure(description: "\(snapshot.skipped) recording(s) could not be read")
        }
        return snapshot.recordings
    }

    /// True when the folder holds a library index, SQLite or legacy JSON.
    static func hasIndex(in directory: URL) -> Bool {
        [fileName, legacyFileName].contains {
            FileManager.default.fileExists(atPath: directory.appendingPathComponent($0).path)
        }
    }

    /// Moves `recordings_metadata.json` into a new `library.sqlite`, once. The import is written
    /// to a temporary file, read back and compared before it takes the final name; the JSON is
    /// then renamed to `recordings_metadata.pre-sqlite.json` and kept as a backup, never written.
    /// Returns false when there is nothing to import. Throws, changing nothing, when the JSON does
    /// not decode or the copy does not match.
    @discardableResult
    static func importLegacyLibrary(in directory: URL) throws -> Bool {
        let fm = FileManager.default
        let legacyURL = directory.appendingPathComponent(legacyFileName)
        let databaseURL = directory.appendingPathComponent(fileName)
        guard fm.fileExists(atPath: legacyURL.path), !fm.fileExists(atPath: databaseURL.path) else { return false }

        let rows = try decoder.decode([Recording].self, from: Data(contentsOf: legacyURL))
        let temporaryURL = directory.appendingPathComponent(fileName + ".importing")
        removeDatabaseFiles(at: temporaryURL)
        do {
            let database = LibraryDatabase(url: temporaryURL)
            try database.sync(rows)
            // Hand the file over without -wal/-shm in rollback mode: a read-only reader (the other
            // build, the CLI) cannot open a WAL file whose -shm is missing. The app's first write
            // connection turns WAL on again.
            try database.exec("PRAGMA journal_mode = DELETE")
            database.close()

            let check = LibraryDatabase(url: temporaryURL, readOnly: true)
            let copied = try check.load()
            check.close()
            guard copied.skipped == 0, copied.recordings == rows else {
                throw Failure(description: "the imported library does not match recordings_metadata.json")
            }
            removeDatabaseFiles(at: temporaryURL, keepingMain: true)
            try fm.moveItem(at: temporaryURL, to: databaseURL)
        } catch {
            removeDatabaseFiles(at: temporaryURL)
            throw error
        }

        var backupURL = directory.appendingPathComponent(legacyBackupFileName)
        if fm.fileExists(atPath: backupURL.path) {
            backupURL = directory.appendingPathComponent(
                "recordings_metadata.pre-sqlite-\(Int(Date().timeIntervalSince1970)).json"
            )
        }
        try? fm.moveItem(at: legacyURL, to: backupURL)
        return true
    }

    private static func removeDatabaseFiles(at url: URL, keepingMain: Bool = false) {
        let suffixes = keepingMain ? ["-wal", "-shm"] : ["", "-wal", "-shm"]
        for suffix in suffixes {
            try? FileManager.default.removeItem(atPath: url.path + suffix)
        }
    }

    // MARK: - Model split

    /// The transcript fields, stored apart from the row.
    struct TranscriptBody: Codable, Equatable {
        var transcriptionText: String?
        var transcriptSegments: [TimedTranscriptSegment]?
        var transcriptHistory: [TranscriptVersion]?
        var sourceCaptionArtifacts: [TranscriptArtifact]?

        init(_ recording: Recording) {
            transcriptionText = recording.transcriptionText
            transcriptSegments = recording.transcriptSegments
            transcriptHistory = recording.transcriptHistory
            sourceCaptionArtifacts = recording.sourceCaptionArtifacts
        }

        var isEmpty: Bool {
            transcriptionText == nil && transcriptSegments == nil && transcriptHistory == nil && sourceCaptionArtifacts == nil
        }

        func apply(to recording: inout Recording) {
            recording.transcriptionText = transcriptionText
            recording.transcriptSegments = transcriptSegments
            recording.transcriptHistory = transcriptHistory
            recording.sourceCaptionArtifacts = sourceCaptionArtifacts
        }
    }

    static func withoutTranscript(_ recording: Recording) -> Recording {
        var row = recording
        row.transcriptionText = nil
        row.transcriptSegments = nil
        row.transcriptHistory = nil
        row.sourceCaptionArtifacts = nil
        return row
    }

    private struct LenientRecording: Decodable {
        let recording: Recording?
        init(from decoder: Decoder) throws { recording = try? Recording(from: decoder) }
    }

    // Dates as in the legacy JSON, so a row reads back exactly as it was imported.
    private static let encoder: JSONEncoder = {
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        return encoder
    }()

    private static let decoder: JSONDecoder = {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        return decoder
    }()

    // MARK: - SQLite

    private static let schema = """
        CREATE TABLE IF NOT EXISTS recordings (
            id TEXT PRIMARY KEY NOT NULL,
            seq INTEGER NOT NULL,
            created_at REAL NOT NULL,
            type TEXT NOT NULL,
            status TEXT NOT NULL,
            audio_file_name TEXT NOT NULL,
            meta BLOB NOT NULL
        );
        CREATE INDEX IF NOT EXISTS recordings_seq ON recordings (seq);
        CREATE INDEX IF NOT EXISTS recordings_created_at ON recordings (created_at);
        CREATE TABLE IF NOT EXISTS transcripts (
            recording_id TEXT PRIMARY KEY NOT NULL,
            body BLOB NOT NULL
        );
        PRAGMA user_version = 1;
        """

    private func open() throws {
        guard db == nil else { return }
        var handle: OpaquePointer?
        let flags = (readOnly ? SQLITE_OPEN_READONLY : SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE) | SQLITE_OPEN_FULLMUTEX
        guard sqlite3_open_v2(url.path, &handle, flags, nil) == SQLITE_OK else {
            let message = handle.map { String(cString: sqlite3_errmsg($0)) } ?? "cannot open"
            sqlite3_close_v2(handle)
            throw Failure(description: "open \(url.lastPathComponent): \(message)")
        }
        db = handle
        sqlite3_busy_timeout(handle, 3000)
        guard !readOnly else { return }
        do {
            // WAL: readers (the other build, the CLI) never block a write; FULL: a committed
            // change survives a power loss, as the atomic JSON write did.
            try exec("PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL;")
            try exec(Self.schema)
        } catch {
            close()
            throw error
        }
    }

    private func exec(_ sql: String) throws {
        guard sqlite3_exec(db, sql, nil, nil, nil) == SQLITE_OK else { throw failure("exec") }
    }

    private func prepare(_ sql: String) throws -> OpaquePointer? {
        var statement: OpaquePointer?
        guard sqlite3_prepare_v2(db, sql, -1, &statement, nil) == SQLITE_OK else { throw failure("prepare") }
        return statement
    }

    private enum Value {
        case text(String), int(Int64), double(Double), blob(Data)
    }

    private func run(_ statement: OpaquePointer?, _ values: [Value]) throws {
        sqlite3_reset(statement)
        sqlite3_clear_bindings(statement)
        let transient = unsafeBitCast(-1, to: sqlite3_destructor_type.self)
        for (offset, value) in values.enumerated() {
            let index = Int32(offset + 1)
            switch value {
            case let .text(text): sqlite3_bind_text(statement, index, text, -1, transient)
            case let .int(number): sqlite3_bind_int64(statement, index, number)
            case let .double(number): sqlite3_bind_double(statement, index, number)
            case let .blob(data):
                _ = data.withUnsafeBytes { sqlite3_bind_blob(statement, index, $0.baseAddress, Int32($0.count), transient) }
            }
        }
        guard sqlite3_step(statement) == SQLITE_DONE else { throw failure("write") }
    }

    private func blob(_ statement: OpaquePointer?, _ column: Int32) -> Data? {
        guard sqlite3_column_type(statement, column) != SQLITE_NULL else { return nil }
        let count = Int(sqlite3_column_bytes(statement, column))
        guard let bytes = sqlite3_column_blob(statement, column) else { return count == 0 ? Data() : nil }
        return Data(bytes: bytes, count: count)
    }

    private func failure(_ action: String) -> Failure {
        Failure(description: "\(action) \(url.lastPathComponent): \(db.map { String(cString: sqlite3_errmsg($0)) } ?? "closed")")
    }
}
