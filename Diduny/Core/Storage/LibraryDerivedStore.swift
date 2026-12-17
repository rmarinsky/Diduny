import Foundation
import SQLite3

/// Values derived from rows, kept in side tables of `library.sqlite` (LIB-3, docs/specs/perf/04-library-notes-pages.md).
protocol LibraryDerivedStoring: AnyObject {
    /// Creates the side tables and triggers (idempotent). Throws when the file cannot take them.
    func prepareSchema() throws
    /// Stored stats of rows that no writer changed since they were computed.
    func loadStats() throws -> [UUID: UsageStatRow.TextStats]
    /// Recomputes rows marked dirty from `rows` (what the file holds, as the app's connection knows it), drops
    /// values of ids not in `rows`, clears those marks. At most `limit` ids.
    func catchUp(rows: [UUID: Recording], limit: Int) throws -> (done: Int, remaining: Int)
}

/// Side tables in `library.sqlite` that only this app writes. Never created by `LibraryDatabase` or the CLI;
/// the other build and the CLI read `recordings` and `transcripts` only and never see them.
///
/// Dirty tracking is plain SQL: triggers on `recordings` and `transcripts` put the id of every inserted or
/// deleted row and every written transcript into `derived_dirty`, whichever build writes, so a stored value is
/// never used for a row that changed outside this code. A title edit (an UPDATE of `recordings`) marks nothing.
///
/// Own connection; used only on `RecordingsLibraryStorage.metadataWriteQueue`.
final class LibraryDerivedStore: LibraryDerivedStoring, @unchecked Sendable {
    struct Failure: Error, CustomStringConvertible {
        let description: String
    }

    let url: URL
    private var db: OpaquePointer?

    #if DEBUG
        /// Values computed by `catchUp`, for tests.
        private(set) var computedStats = 0
    #endif

    init(url: URL) {
        self.url = url
    }

    deinit { close() }

    func close() {
        if let db { sqlite3_close_v2(db) }
        db = nil
    }

    /// The store the settings ask for, or nil when its flag is off (then nothing is created).
    static func fromSettings(url: URL, settings: SettingsStorage = .shared) -> LibraryDerivedStore? {
        settings.perfStoredWordCounts ? LibraryDerivedStore(url: url) : nil
    }

    // MARK: - Schema

    /// The triggers mark ids only; `INSERT OR REPLACE INTO transcripts` fires DELETE and INSERT, both mark.
    /// Drop order for a later build that removes this: the triggers first, then the tables (a trigger on a
    /// missing table makes every write of `recordings` / `transcripts` fail).
    static let schema = """
        CREATE TABLE IF NOT EXISTS derived_dirty (id TEXT PRIMARY KEY NOT NULL);
        CREATE TRIGGER IF NOT EXISTS derived_dirty_rec_ins AFTER INSERT ON recordings
            BEGIN INSERT OR IGNORE INTO derived_dirty(id) VALUES (NEW.id); END;
        CREATE TRIGGER IF NOT EXISTS derived_dirty_rec_del AFTER DELETE ON recordings
            BEGIN INSERT OR IGNORE INTO derived_dirty(id) VALUES (OLD.id); END;
        CREATE TRIGGER IF NOT EXISTS derived_dirty_tr_ins AFTER INSERT ON transcripts
            BEGIN INSERT OR IGNORE INTO derived_dirty(id) VALUES (NEW.recording_id); END;
        CREATE TRIGGER IF NOT EXISTS derived_dirty_tr_upd AFTER UPDATE ON transcripts
            BEGIN INSERT OR IGNORE INTO derived_dirty(id) VALUES (NEW.recording_id); END;
        CREATE TRIGGER IF NOT EXISTS derived_dirty_tr_del AFTER DELETE ON transcripts
            BEGIN INSERT OR IGNORE INTO derived_dirty(id) VALUES (OLD.recording_id); END;
        CREATE TABLE IF NOT EXISTS recording_stats (
            id TEXT PRIMARY KEY NOT NULL,
            word_count INTEGER NOT NULL,
            has_readable INTEGER NOT NULL
        );
        """

    func prepareSchema() throws {
        try open()
        try exec("BEGIN IMMEDIATE")
        do {
            let statsExisted = try tableExists("recording_stats")
            try exec(Self.schema)
            // First creation: every row needs a value once (the backfill runs in batches afterwards).
            if !statsExisted {
                try exec("INSERT OR IGNORE INTO derived_dirty(id) SELECT id FROM recordings")
            }
            try exec("COMMIT")
        } catch {
            _ = try? exec("ROLLBACK")
            throw error
        }
    }

    // MARK: - Read

    func loadStats() throws -> [UUID: UsageStatRow.TextStats] {
        try open()
        let statement = try prepare("""
            SELECT id, word_count, has_readable FROM recording_stats
            WHERE id NOT IN (SELECT id FROM derived_dirty)
            """)
        defer { sqlite3_finalize(statement) }
        var stats: [UUID: UsageStatRow.TextStats] = [:]
        while true {
            let step = sqlite3_step(statement)
            if step == SQLITE_DONE { break }
            guard step == SQLITE_ROW else { throw failure("read stats") }
            guard let text = sqlite3_column_text(statement, 0), let id = UUID(uuidString: String(cString: text)) else { continue }
            stats[id] = UsageStatRow.TextStats(
                wordCount: Int(sqlite3_column_int64(statement, 1)),
                hasReadableTranscript: sqlite3_column_int64(statement, 2) != 0
            )
        }
        return stats
    }

    func dirtyCount() throws -> Int {
        try open()
        let statement = try prepare("SELECT count(*) FROM derived_dirty")
        defer { sqlite3_finalize(statement) }
        guard sqlite3_step(statement) == SQLITE_ROW else { throw failure("count") }
        return Int(sqlite3_column_int64(statement, 0))
    }

    // MARK: - Write

    func catchUp(rows: [UUID: Recording], limit: Int = .max) throws -> (done: Int, remaining: Int) {
        try open()
        var done = 0
        while done < limit {
            let ids = try dirtyIDs(limit: min(Self.batchSize, limit - done))
            guard !ids.isEmpty else { break }
            try exec("BEGIN IMMEDIATE")
            do {
                let putStats = try prepare("INSERT OR REPLACE INTO recording_stats (id, word_count, has_readable) VALUES (?, ?, ?)")
                defer { sqlite3_finalize(putStats) }
                let dropStats = try prepare("DELETE FROM recording_stats WHERE id = ?")
                defer { sqlite3_finalize(dropStats) }
                let clear = try prepare("DELETE FROM derived_dirty WHERE id = ?")
                defer { sqlite3_finalize(clear) }
                for id in ids {
                    if let uuid = UUID(uuidString: id), let row = rows[uuid] {
                        // perf-rule: transcript-access ok — the derived layer computes the stored count, off main
                        let stats = UsageStatRow.textStats(row.transcriptionText)
                        try run(putStats, [.text(id), .int(Int64(stats.wordCount)), .int(stats.hasReadableTranscript ? 1 : 0)])
                        #if DEBUG
                            computedStats += 1
                        #endif
                    } else {
                        try run(dropStats, [.text(id)])
                    }
                    try run(clear, [.text(id)])
                }
                try exec("COMMIT")
            } catch {
                _ = try? exec("ROLLBACK")
                throw error
            }
            done += ids.count
        }
        return (done, try dirtyCount())
    }

    static let batchSize = 500

    private func dirtyIDs(limit: Int) throws -> [String] {
        let statement = try prepare("SELECT id FROM derived_dirty LIMIT ?")
        defer { sqlite3_finalize(statement) }
        sqlite3_bind_int64(statement, 1, Int64(limit))
        var ids: [String] = []
        while sqlite3_step(statement) == SQLITE_ROW {
            if let text = sqlite3_column_text(statement, 0) { ids.append(String(cString: text)) }
        }
        return ids
    }

    // MARK: - SQLite

    private func open() throws {
        guard db == nil else { return }
        // The file must exist: the library's own connection creates it and its tables.
        guard FileManager.default.fileExists(atPath: url.path) else { throw Failure(description: "no library file") }
        var handle: OpaquePointer?
        guard sqlite3_open_v2(url.path, &handle, SQLITE_OPEN_READWRITE | SQLITE_OPEN_FULLMUTEX, nil) == SQLITE_OK else {
            let message = handle.map { String(cString: sqlite3_errmsg($0)) } ?? "cannot open"
            sqlite3_close_v2(handle)
            throw Failure(description: "open derived \(url.lastPathComponent): \(message)")
        }
        db = handle
        sqlite3_busy_timeout(handle, 3000)
        // Derived values can be recomputed: no fsync per commit (WAL is already on for the file).
        _ = try? exec("PRAGMA synchronous = NORMAL")
    }

    private func tableExists(_ name: String) throws -> Bool {
        let statement = try prepare("SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = ?")
        defer { sqlite3_finalize(statement) }
        let transient = unsafeBitCast(-1, to: sqlite3_destructor_type.self)
        sqlite3_bind_text(statement, 1, name, -1, transient)
        return sqlite3_step(statement) == SQLITE_ROW
    }

    func exec(_ sql: String) throws {
        guard sqlite3_exec(db, sql, nil, nil, nil) == SQLITE_OK else { throw failure("exec") }
    }

    private func prepare(_ sql: String) throws -> OpaquePointer? {
        var statement: OpaquePointer?
        guard sqlite3_prepare_v2(db, sql, -1, &statement, nil) == SQLITE_OK else { throw failure("prepare") }
        return statement
    }

    private enum Value {
        case text(String), int(Int64)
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
            }
        }
        guard sqlite3_step(statement) == SQLITE_DONE else { throw failure("write") }
    }

    private func failure(_ action: String) -> Failure {
        Failure(description: "\(action) derived \(url.lastPathComponent): \(db.map { String(cString: sqlite3_errmsg($0)) } ?? "closed")")
    }
}

/// Runs a `LibraryDerivedStoring` next to the library's writes, on the library's write queue. Every failure is
/// logged and ignored: it never fails or rolls back a library write, which committed already.
final class LibraryDerivedPipeline: @unchecked Sendable {
    private let store: LibraryDerivedStoring
    private let database: LibraryDatabase
    private let queue: DispatchQueue
    /// Stored stats and the text they were computed from, delivered once per launch after the first full catch-up.
    var onStats: ((_ seeded: [UUID: (text: String?, stats: UsageStatRow.TextStats)]) -> Void)?

    // Queue-confined state.
    private var started = false
    private var ready = false
    private var failed = false
    private var deliveredStats = false
    private var stepQueued = false

    init(store: LibraryDerivedStoring, database: LibraryDatabase, queue: DispatchQueue) {
        self.store = store
        self.database = database
        self.queue = queue
    }

    /// After the library loaded: create the tables if needed and start the backfill.
    func start() {
        queue.async {
            self.started = true
            self.step()
        }
    }

    /// On the queue, after a successful write of the library.
    func afterPersist() {
        dispatchPrecondition(condition: .onQueue(queue))
        guard started, !failed else { return }
        enqueueStep()
    }

    private func enqueueStep() {
        guard !stepQueued else { return }
        stepQueued = true
        // A separate block, so a synchronous write that called `afterPersist` returns at once and user writes
        // interleave with the backfill batches.
        queue.async {
            self.stepQueued = false
            self.step()
        }
    }

    private func ensureReady() -> Bool {
        if ready { return true }
        guard !failed, database.fileExists else { return false }
        do {
            try store.prepareSchema()
            ready = true
            return true
        } catch {
            failed = true
            Log.app.error("[LibraryDerived] side tables unavailable; counting in memory: \(String(describing: error))")
            return false
        }
    }

    private func step() {
        guard started, ensureReady() else { return }
        do {
            let rows = database.currentRows
            let result = try store.catchUp(rows: rows, limit: LibraryDerivedStore.batchSize)
            if result.remaining > 0 {
                enqueueStep()
                return
            }
            if !deliveredStats, let onStats {
                deliveredStats = true
                let stored = try store.loadStats()
                var seeded: [UUID: (text: String?, stats: UsageStatRow.TextStats)] = [:]
                seeded.reserveCapacity(stored.count)
                for (id, stats) in stored {
                    guard let row = rows[id] else { continue }
                    // perf-rule: transcript-access ok — the text a stored count belongs to (validity check)
                    seeded[id] = (row.transcriptionText, stats)
                }
                Log.app.info("[LibraryDerived] stored stats loaded: \(seeded.count, privacy: .public) rows")
                onStats(seeded)
            }
        } catch {
            Log.app.error("[LibraryDerived] catch-up failed: \(String(describing: error))")
        }
    }

    /// Tests: runs queued steps until nothing is dirty or the store fails.
    func drainForTests() {
        for _ in 0 ..< 1000 {
            queue.sync {}
            let idle = queue.sync { !stepQueued }
            if idle { return }
        }
    }
}
