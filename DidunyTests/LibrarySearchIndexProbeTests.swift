@testable import Diduny
import SQLite3
import XCTest

/// LIB-1b safety net (C1, information): what the running SQLite offers for a trigram index. Printed, not a gate;
/// the owner runs it on a macOS 14 machine (FTS5 trigram needs SQLite 3.34, `contentless_delete` 3.43).
final class LibrarySearchIndexProbeTests: XCTestCase {
    private func works(_ sql: String) -> Bool {
        var db: OpaquePointer?
        defer { sqlite3_close_v2(db) }
        guard sqlite3_open_v2(":memory:", &db, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE, nil) == SQLITE_OK else { return false }
        return sqlite3_exec(db, sql, nil, nil, nil) == SQLITE_OK
    }

    func test_ftsAvailability_probe() {
        let version = String(cString: sqlite3_libversion())
        let fts5 = works("CREATE VIRTUAL TABLE t USING fts5(b)")
        let trigram = works("CREATE VIRTUAL TABLE t USING fts5(b, tokenize='trigram case_sensitive 1')")
        let contentless = works("""
            CREATE VIRTUAL TABLE t USING fts5(b, tokenize='trigram case_sensitive 1', content='', contentless_delete=1);
            INSERT INTO t(rowid, b) VALUES (1, 'hello world'); DELETE FROM t WHERE rowid = 1;
            """)
        print("LIB-1b probe: SQLite \(version), fts5=\(fts5), trigram=\(trigram), contentless_delete=\(contentless), " +
              "macOS \(ProcessInfo.processInfo.operatingSystemVersionString)")
        XCTAssertFalse(version.isEmpty)
    }
}
