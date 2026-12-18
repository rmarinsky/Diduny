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
    /// True when the trigram search index is built and kept (LIB-1b).
    var maintainsSearchIndex: Bool { get }
}

extension LibraryDerivedStoring {
    var maintainsSearchIndex: Bool { false }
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

    /// What this store keeps. A part that is off is dropped from the file when the store prepares, so its rows
    /// can never be stale when it is turned on again (dirty marks are cleared for the parts that are on).
    struct Parts: OptionSet, Sendable {
        let rawValue: Int
        /// LIB-3: `recording_stats`.
        static let stats = Parts(rawValue: 1)
        /// LIB-1b: `search_doc` + `recording_search` (FTS5 trigram, contentless) + the `recordings` UPDATE trigger.
        static let search = Parts(rawValue: 2)
    }

    let url: URL
    let parts: Parts
    fileprivate var db: OpaquePointer?
    /// `parts` minus a search index this SQLite cannot build (probe at prepare).
    private(set) var activeParts: Parts = []

    #if DEBUG
        /// Values computed by `catchUp`, for tests.
        private(set) var computedStats = 0
        private(set) var indexedDocs = 0
    #endif

    init(url: URL, parts: Parts = [.stats]) {
        self.url = url
        self.parts = parts
    }

    var maintainsSearchIndex: Bool { activeParts.contains(.search) }

    deinit { close() }

    func close() {
        if let db { sqlite3_close_v2(db) }
        db = nil
    }

    /// The store the settings ask for, or nil when its flag is off (then nothing is created).
    static func fromSettings(url: URL, settings: SettingsStorage = .shared) -> LibraryDerivedStore? {
        var parts: Parts = []
        if settings.perfStoredWordCounts { parts.insert(.stats) }
        if settings.perfSearchIndex { parts.insert(.search) }
        return parts.isEmpty ? nil : LibraryDerivedStore(url: url, parts: parts)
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
        """

    static let statsSchema = """
        CREATE TABLE IF NOT EXISTS recording_stats (
            id TEXT PRIMARY KEY NOT NULL,
            word_count INTEGER NOT NULL,
            has_readable INTEGER NOT NULL
        );
        """

    /// LIB-1b. Search keys also depend on meta fields (title, tags, meeting), hence the UPDATE trigger.
    /// Drop order: `derived_dirty_rec_upd`, then `recording_search`, then `search_doc`.
    static let searchSchema = """
        CREATE TABLE IF NOT EXISTS search_doc (fts_rowid INTEGER PRIMARY KEY, id TEXT UNIQUE NOT NULL);
        CREATE VIRTUAL TABLE IF NOT EXISTS recording_search USING fts5(
            body, tokenize='trigram case_sensitive 1', content='', contentless_delete=1);
        CREATE TRIGGER IF NOT EXISTS derived_dirty_rec_upd AFTER UPDATE ON recordings
            BEGIN INSERT OR IGNORE INTO derived_dirty(id) VALUES (NEW.id); END;
        """

    /// True when this SQLite builds a contentless trigram FTS5 table (tried in memory, nothing on disk).
    static let searchIndexAvailable: Bool = {
        var db: OpaquePointer?
        defer { sqlite3_close_v2(db) }
        guard sqlite3_open_v2(":memory:", &db, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE, nil) == SQLITE_OK else { return false }
        return sqlite3_exec(db, """
            CREATE VIRTUAL TABLE t USING fts5(b, tokenize='trigram case_sensitive 1', content='', contentless_delete=1);
            INSERT INTO t(rowid, b) VALUES (1, 'abcd'); DELETE FROM t WHERE rowid = 1;
            """, nil, nil, nil) == SQLITE_OK
    }()

    func prepareSchema() throws {
        try open()
        var active = parts
        if active.contains(.search), !Self.searchIndexAvailable {
            active.remove(.search)
            Log.app.notice("[LibraryDerived] SQLite has no contentless trigram FTS5; search uses the in-memory scan")
        }
        try exec("BEGIN IMMEDIATE")
        do {
            try exec(Self.schema)
            var markAll = false
            if active.contains(.stats) {
                markAll = try !tableExists("recording_stats") || markAll
                try exec(Self.statsSchema)
            } else {
                try exec("DROP TABLE IF EXISTS recording_stats")
            }
            if active.contains(.search) {
                if try !tableExists("search_doc") {
                    markAll = true
                    // A document table left without its id map holds rows nobody can delete: start it again.
                    try exec("DROP TABLE IF EXISTS recording_search")
                }
                try exec(Self.searchSchema)
            } else if Self.searchIndexAvailable {
                try exec("""
                    DROP TRIGGER IF EXISTS derived_dirty_rec_upd;
                    DROP TABLE IF EXISTS recording_search;
                    DROP TABLE IF EXISTS search_doc;
                    """)
            } else {
                try exec("DROP TRIGGER IF EXISTS derived_dirty_rec_upd; DROP TABLE IF EXISTS search_doc;")
            }
            // First creation of a part: every row needs a value once (the backfill runs in batches afterwards).
            if markAll {
                try exec("INSERT OR IGNORE INTO derived_dirty(id) SELECT id FROM recordings")
            }
            try exec("COMMIT")
        } catch {
            _ = try? exec("ROLLBACK")
            throw error
        }
        activeParts = active
    }

    /// The text a row is indexed under: its search key in NFC, with the field separator NUL replaced by U+001F
    /// (SQLite text holds no NUL). A query never contains U+001F (see `RecordingsLibraryStorage.indexQuery`).
    static func indexedText(_ row: Recording) -> String {
        row.searchableText.precomposedStringWithCanonicalMapping.replacingOccurrences(of: "\u{0}", with: "\u{1F}")
    }

    // MARK: - Read

    func loadStats() throws -> [UUID: UsageStatRow.TextStats] {
        try open()
        guard activeParts.contains(.stats) else { return [:] }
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
                let clear = try prepare("DELETE FROM derived_dirty WHERE id = ?")
                defer { sqlite3_finalize(clear) }
                let stats = activeParts.contains(.stats) ? try StatsWriter(self) : nil
                defer { stats?.finalize() }
                let search = activeParts.contains(.search) ? try SearchWriter(self) : nil
                defer { search?.finalize() }
                for id in ids {
                    let row = UUID(uuidString: id).flatMap { rows[$0] }
                    try stats?.update(id, row)
                    try search?.update(id, row)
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

    private final class StatsWriter {
        let store: LibraryDerivedStore
        let put: OpaquePointer?
        let drop: OpaquePointer?

        init(_ store: LibraryDerivedStore) throws {
            self.store = store
            put = try store.prepare("INSERT OR REPLACE INTO recording_stats (id, word_count, has_readable) VALUES (?, ?, ?)")
            drop = try store.prepare("DELETE FROM recording_stats WHERE id = ?")
        }

        func update(_ id: String, _ row: Recording?) throws {
            guard let row else { return try store.run(drop, [.text(id)]) }
            // perf-rule: transcript-access ok — the derived layer computes the stored count, off main
            let stats = UsageStatRow.textStats(row.transcriptionText)
            try store.run(put, [.text(id), .int(Int64(stats.wordCount)), .int(stats.hasReadableTranscript ? 1 : 0)])
            #if DEBUG
                store.computedStats += 1
            #endif
        }

        func finalize() {
            sqlite3_finalize(put)
            sqlite3_finalize(drop)
        }
    }

    private final class SearchWriter {
        let store: LibraryDerivedStore
        let find: OpaquePointer?
        let newDoc: OpaquePointer?
        let dropDoc: OpaquePointer?
        let dropText: OpaquePointer?
        let putText: OpaquePointer?

        init(_ store: LibraryDerivedStore) throws {
            self.store = store
            find = try store.prepare("SELECT fts_rowid FROM search_doc WHERE id = ?")
            newDoc = try store.prepare("INSERT INTO search_doc (id) VALUES (?)")
            dropDoc = try store.prepare("DELETE FROM search_doc WHERE id = ?")
            dropText = try store.prepare("DELETE FROM recording_search WHERE rowid = ?")
            putText = try store.prepare("INSERT INTO recording_search (rowid, body) VALUES (?, ?)")
        }

        func update(_ id: String, _ row: Recording?) throws {
            sqlite3_reset(find)
            sqlite3_clear_bindings(find)
            let transient = unsafeBitCast(-1, to: sqlite3_destructor_type.self)
            sqlite3_bind_text(find, 1, id, -1, transient)
            let existing: Int64? = sqlite3_step(find) == SQLITE_ROW ? sqlite3_column_int64(find, 0) : nil
            sqlite3_reset(find)
            if let existing { try store.run(dropText, [.int(existing)]) }
            guard let row else {
                if existing != nil { try store.run(dropDoc, [.text(id)]) }
                return
            }
            let rowid: Int64
            if let existing {
                rowid = existing
            } else {
                try store.run(newDoc, [.text(id)])
                rowid = sqlite3_last_insert_rowid(store.db)
            }
            try store.run(putText, [.int(rowid), .text(LibraryDerivedStore.indexedText(row))])
            #if DEBUG
                store.indexedDocs += 1
            #endif
        }

        func finalize() {
            for statement in [find, newDoc, dropDoc, dropText, putText] { sqlite3_finalize(statement) }
        }
    }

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

    fileprivate func prepare(_ sql: String) throws -> OpaquePointer? {
        var statement: OpaquePointer?
        guard sqlite3_prepare_v2(db, sql, -1, &statement, nil) == SQLITE_OK else { throw failure("prepare") }
        return statement
    }

    fileprivate enum Value {
        case text(String), int(Int64)
    }

    fileprivate func run(_ statement: OpaquePointer?, _ values: [Value]) throws {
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
    /// LIB-1b: the search index holds exactly the rows of this own-rows revision (sent after each full catch-up).
    var onIndexed: ((_ revision: Int) -> Void)?

    // Queue-confined state.
    private var started = false
    private var ready = false
    private var failed = false
    private var deliveredStats = false
    private var stepQueued = false
    /// Revision of the rows `database.currentRows` holds: the last snapshot written, or the loaded one.
    private var persistedRevision: Int?

    init(store: LibraryDerivedStoring, database: LibraryDatabase, queue: DispatchQueue) {
        self.store = store
        self.database = database
        self.queue = queue
    }

    /// After the library loaded: create the tables if needed and start the backfill. `revision`: the own rows'
    /// revision of the loaded library (what the connection read, apart from rows the load hid).
    func start(revision: Int) {
        queue.async {
            if self.persistedRevision == nil { self.persistedRevision = revision }
            self.started = true
            self.step()
        }
    }

    /// On the queue, after a successful write of the snapshot of own-rows revision `revision`.
    func afterPersist(revision: Int) {
        dispatchPrecondition(condition: .onQueue(queue))
        persistedRevision = revision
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
            if store.maintainsSearchIndex, let persistedRevision, let onIndexed {
                onIndexed(persistedRevision)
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

/// Read-only queries of the search index (LIB-1b), on the main actor with its own connection. WAL: never blocks
/// the library's writer and never sees a half-written catch-up.
final class LibrarySearchIndexReader {
    let url: URL
    private var db: OpaquePointer?
    private var statement: OpaquePointer?

    init(url: URL) {
        self.url = url
    }

    deinit {
        sqlite3_finalize(statement)
        if let db { sqlite3_close_v2(db) }
    }

    /// Ids whose indexed text contains `phrase` (an FTS5 string, already quoted). A superset of the exact
    /// matches; the caller checks each one against its search key.
    func candidates(_ phrase: String) throws -> Set<UUID> {
        if db == nil {
            var handle: OpaquePointer?
            guard sqlite3_open_v2(url.path, &handle, SQLITE_OPEN_READONLY | SQLITE_OPEN_FULLMUTEX, nil) == SQLITE_OK else {
                sqlite3_close_v2(handle)
                throw LibraryDerivedStore.Failure(description: "open search index")
            }
            db = handle
            sqlite3_busy_timeout(handle, 500)
        }
        if statement == nil {
            guard sqlite3_prepare_v2(db, """
                SELECT d.id FROM recording_search s JOIN search_doc d ON d.fts_rowid = s.rowid
                WHERE recording_search MATCH ?
                """, -1, &statement, nil) == SQLITE_OK else {
                throw LibraryDerivedStore.Failure(description: "prepare search: \(String(cString: sqlite3_errmsg(db)))")
            }
        }
        sqlite3_reset(statement)
        sqlite3_clear_bindings(statement)
        let transient = unsafeBitCast(-1, to: sqlite3_destructor_type.self)
        sqlite3_bind_text(statement, 1, phrase, -1, transient)
        defer { sqlite3_reset(statement) }
        var ids = Set<UUID>()
        while true {
            let step = sqlite3_step(statement)
            if step == SQLITE_DONE { break }
            guard step == SQLITE_ROW else { throw LibraryDerivedStore.Failure(description: "search: \(String(cString: sqlite3_errmsg(db)))") }
            if let text = sqlite3_column_text(statement, 0), let id = UUID(uuidString: String(cString: text)) { ids.insert(id) }
        }
        return ids
    }
}
