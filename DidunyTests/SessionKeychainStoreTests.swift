@testable import Diduny
import XCTest

/// The auth session lives in one Keychain item, so macOS asks for it at most once.
final class SessionKeychainStoreTests: XCTestCase {
    private let legacy = [
        "auth_access_token": "access", "auth_refresh_token": "refresh",
        "auth_access_token_expires_at": "4102444800000", "auth_user_email": "demo@example.com",
        "auth_user_id": "user-1", "auth_google_account": #"{"email":"demo@example.com"}"#,
    ]

    func testSixOldItemsBecomeOne() {
        let backing = CountingStore(values: legacy)
        let store = SessionKeychainStore(backing: backing)

        for (key, value) in legacy { XCTAssertEqual(store.read(key: key), value) }
        XCTAssertEqual(Set(backing.values.keys), [SessionKeychainStore.item])
    }

    func testAStoredSessionIsReadFromTheKeychainOnce() {
        let backing = CountingStore(values: legacy)
        _ = SessionKeychainStore(backing: backing).read(key: "auth_access_token") // migrates
        backing.lookups = 0

        let store = SessionKeychainStore(backing: backing)
        for key in legacy.keys { XCTAssertNotNil(store.read(key: key)) }
        XCTAssertEqual(backing.lookups, 1)
    }

    func testTheKeychainIsNotTouchedBeforeSignIn() throws {
        let backing = CountingStore(values: legacy)
        var signedIn = false
        let store = SessionKeychainStore(backing: backing) { signedIn }

        XCTAssertNil(store.read(key: "auth_access_token"))
        XCTAssertFalse(store.readFailed)
        store.delete(key: "auth_access_token")
        XCTAssertEqual(backing.lookups, 0)
        XCTAssertEqual(backing.values, legacy)

        try store.save(key: "auth_access_token", value: "new")
        signedIn = true
        XCTAssertEqual(store.read(key: "auth_access_token"), "new")
        XCTAssertEqual(backing.lookups, 0)
    }

    func testResetRemovesEveryItemWithoutReadingAndBeforeSignIn() {
        let backing = CountingStore(values: legacy.merging([SessionKeychainStore.item: "{}"]) { $1 })
        SessionKeychainStore(backing: backing) { false }.removeAll()
        XCTAssertTrue(backing.values.isEmpty)
        XCTAssertEqual(backing.lookups, 0)
    }

    func testSignOutRemovesOldItemsThatWereNotMoved() {
        let backing = CountingStore(values: legacy, failsSaving: true)
        let store = SessionKeychainStore(backing: backing)
        XCTAssertEqual(store.read(key: "auth_access_token"), "access")

        legacy.keys.forEach(store.delete(key:))
        XCTAssertTrue(backing.values.isEmpty)
    }

    func testANewSessionIsSavedAndRemoved() throws {
        let backing = CountingStore()
        let store = SessionKeychainStore(backing: backing)
        try store.save(key: "auth_access_token", value: "access")
        XCTAssertEqual(SessionKeychainStore(backing: backing).read(key: "auth_access_token"), "access")

        store.delete(key: "auth_access_token")
        XCTAssertTrue(backing.values.isEmpty)
    }

    func testAnItemThatCannotBeReadIsKept() {
        let backing = CountingStore(values: [SessionKeychainStore.item: "{}"], unreadable: [SessionKeychainStore.item])
        let store = SessionKeychainStore(backing: backing)

        XCTAssertNil(store.read(key: "auth_access_token"))
        XCTAssertTrue(store.readFailed)
        store.delete(key: "auth_access_token")
        XCTAssertNotNil(backing.values[SessionKeychainStore.item])
    }

    /// "Deny" in the Keychain dialog must not sign the user out for good.
    @MainActor
    func testSignedInUserKeepsTheSessionWhenTheKeychainRefuses() {
        let backing = CountingStore(values: [SessionKeychainStore.item: "{}"], unreadable: [SessionKeychainStore.item])
        let service = AuthService(
            baseURL: "https://api.test", tokenStore: SessionKeychainStore(backing: backing), migrateLegacySession: false
        )

        XCTAssertFalse(service.isLoggedIn)
        XCTAssertNotNil(backing.values[SessionKeychainStore.item])
    }
}

private final class CountingStore: AuthTokenStore, @unchecked Sendable {
    var values: [String: String]
    var lookups = 0
    private let unreadable: Set<String>

    private let failsSaving: Bool

    init(values: [String: String] = [:], unreadable: Set<String> = [], failsSaving: Bool = false) {
        self.values = values
        self.unreadable = unreadable
        self.failsSaving = failsSaving
    }

    func save(key: String, value: String) throws {
        if failsSaving { throw CocoaError(.fileWriteUnknown) }
        values[key] = value
    }
    func read(key: String) -> String? { if case let .found(value) = lookup(key: key) { value } else { nil } }
    func delete(key: String) { values[key] = nil }
    func lookup(key: String) -> StoredValue {
        lookups += 1
        if unreadable.contains(key) { return .unreadable }
        return values[key].map(StoredValue.found) ?? .missing
    }
}
