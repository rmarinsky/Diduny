import Foundation

/// Keeps the whole auth session in one Keychain item. macOS asks for each item on its own when the
/// app's signature does not match, so six items meant six password dialogs.
final class SessionKeychainStore: AuthTokenStore, @unchecked Sendable {
    static let shared = SessionKeychainStore(backing: KeychainManager.shared) { AuthService.hasStoredSession }
    static let item = "auth_session"
    /// The items of earlier versions, moved into `item` on the first read.
    private static let legacyKeys = [
        "auth_access_token", "auth_refresh_token", "auth_access_token_expires_at",
        "auth_user_email", "auth_user_id", "auth_google_account",
    ]

    private let backing: any AuthTokenStore
    /// False while nobody has signed in: the Keychain is then not read, so macOS does not ask for it.
    private let hasSession: () -> Bool
    private let lock = NSLock()
    private var values: [String: String]?
    private var unreadable = false

    init(backing: any AuthTokenStore, hasSession: @escaping () -> Bool = { true }) {
        self.backing = backing
        self.hasSession = hasSession
    }

    /// The Keychain refused the read (for example "Deny"). The session is kept for the next launch.
    var readFailed: Bool {
        lock.withLock { _ = loaded(); return unreadable }
    }

    func read(key: String) -> String? {
        lock.withLock { loaded()[key] }
    }

    func save(key: String, value: String) throws {
        try lock.withLock {
            var all = loaded()
            all[key] = value
            try backing.save(key: Self.item, value: Self.encode(all))
            values = all
            unreadable = false
        }
    }

    func delete(key: String) {
        lock.withLock {
            var all = loaded()
            guard !unreadable, all.removeValue(forKey: key) != nil else { return }
            values = all
            if all.isEmpty { removeItems() } else { try? backing.save(key: Self.item, value: Self.encode(all)) }
        }
    }

    /// Removes the session without reading it first (UI test reset).
    func removeAll() {
        lock.withLock {
            removeItems()
            values = [:]
            unreadable = false
        }
    }

    /// The old items too: they are still there when the move into `item` failed.
    private func removeItems() {
        backing.delete(key: Self.item)
        Self.legacyKeys.forEach(backing.delete(key:))
    }

    private func loaded() -> [String: String] {
        if let values { return values }
        guard hasSession() else { return [:] }
        var all: [String: String] = [:]
        switch backing.lookup(key: Self.item) {
        case let .found(json):
            all = (try? JSONDecoder().decode([String: String].self, from: Data(json.utf8))) ?? [:]
        case .unreadable:
            unreadable = true
        case .missing:
            for key in Self.legacyKeys {
                switch backing.lookup(key: key) {
                case let .found(value): all[key] = value
                case .unreadable: unreadable = true
                case .missing: break
                }
            }
            if unreadable {
                all = [:]
            } else if !all.isEmpty, (try? backing.save(key: Self.item, value: Self.encode(all))) != nil {
                Self.legacyKeys.forEach(backing.delete(key:))
            }
        }
        values = all
        return all
    }

    private static func encode(_ values: [String: String]) -> String {
        String(decoding: (try? JSONEncoder().encode(values)) ?? Data("{}".utf8), as: UTF8.self)
    }
}
