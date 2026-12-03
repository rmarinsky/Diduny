import Foundation
import Security

final class KeychainManager: AuthTokenStore, @unchecked Sendable {
    static let shared = KeychainManager()

    private let serviceName = Bundle.main.bundleIdentifier ?? "ua.com.rmarinsky.diduny"

    private init() {}

    // MARK: - Generic String Storage

    func save(key: String, value: String) throws {
        guard let data = value.data(using: .utf8) else { return }

        // Try to update existing item first
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: serviceName,
            kSecAttrAccount as String: key,
        ]

        let attributes: [String: Any] = [
            kSecValueData as String: data,
            kSecAttrAccessible as String: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly,
        ]

        let updateStatus = SecItemUpdate(query as CFDictionary, attributes as CFDictionary)

        if updateStatus == errSecItemNotFound {
            // Item doesn't exist yet — add it
            var addQuery = query
            addQuery[kSecValueData as String] = data
            addQuery[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
            let addStatus = SecItemAdd(addQuery as CFDictionary, nil)
            guard addStatus == errSecSuccess else {
                throw KeychainError.saveFailed
            }
        } else if updateStatus != errSecSuccess {
            throw KeychainError.saveFailed
        }
    }

    func read(key: String) -> String? {
        if case let .found(value) = lookup(key: key) { value } else { nil }
    }

    func lookup(key: String) -> StoredValue {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: serviceName,
            kSecAttrAccount as String: key,
            kSecReturnData as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne,
        ]

        var result: AnyObject?
        let status = SecItemCopyMatching(query as CFDictionary, &result)
        if status == errSecItemNotFound { return .missing }
        guard status == errSecSuccess, let data = result as? Data, let value = String(data: data, encoding: .utf8) else {
            return .unreadable
        }
        return .found(value)
    }

    func delete(key: String) {
        delete(serviceName: serviceName, key: key)
    }

    func delete(serviceName: String, key: String) {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: serviceName,
            kSecAttrAccount as String: key,
        ]
        SecItemDelete(query as CFDictionary)
    }
}
