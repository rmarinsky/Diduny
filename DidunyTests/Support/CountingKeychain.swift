@testable import Diduny
import Foundation

/// An in-memory `AuthTokenStore` that counts its calls (DICT-3: Keychain reads per recording).
final class CountingKeychain: AuthTokenStore, @unchecked Sendable {
    private let lock = NSLock()
    private var items: [String: String] = [:]
    private(set) var reads = 0
    private(set) var saves = 0
    private(set) var deletes = 0

    func save(key: String, value: String) throws {
        lock.withLock {
            saves += 1
            items[key] = value
        }
    }

    func read(key: String) -> String? {
        lock.withLock {
            reads += 1
            return items[key]
        }
    }

    func delete(key: String) {
        lock.withLock {
            deletes += 1
            items[key] = nil
        }
    }

    func resetCounts() {
        lock.withLock {
            reads = 0
            saves = 0
            deletes = 0
        }
    }
}
