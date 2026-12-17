@testable import Diduny
import XCTest

/// DICT-3: which providers have a key, as routing sees it, and how often that asks the Keychain.
@MainActor
final class RouteKeyReadTests: XCTestCase {
    private let elevenLabs = STTProviderID.elevenLabs
    private var keychain: CountingKeychain!
    private var keyStore: ProviderKeyStore!

    override func setUp() {
        super.setUp()
        keychain = CountingKeychain()
        keyStore = ProviderKeyStore(backend: keychain)
    }

    private func plan(_ context: RoutingContext) -> ExecutionPlan? {
        ProviderEngineRouting.byokPlan(
            for: .dictation, providerID: elevenLabs,
            selection: JobProviderSelection(providerID: elevenLabs, modelID: ElevenLabsProvider.realtimeModelID),
            context: context
        )
    }

    private func settle() async {
        for _ in 0 ..< 10 { await Task.yield() }
    }

    // MARK: - C1

    func test_routingContextListsElevenLabsOnlyWithKey() throws {
        let store = keyStore!
        XCTAssertEqual(AppDelegate.routingContext(hasKey: { store.hasKey(for: $0) }, signedIn: false).providersWithKey, [])
        try store.save("sk_test_key", for: elevenLabs)
        let context = AppDelegate.routingContext(hasKey: { store.hasKey(for: $0) }, signedIn: true)
        XCTAssertEqual(context.providersWithKey, [elevenLabs])
        XCTAssertTrue(context.didunyTranslationAvailable)
    }

    func test_keyRemovedInSettingsIsSeenAtNextStart() async throws {
        let store = keyStore!
        let cache = EngineReadinessCache(hasKey: { store.hasKey(for: $0) }, observe: true)
        let context = { AppDelegate.routingContext(hasKey: cache.hasKey(for:), signedIn: false) }
        XCTAssertNil(plan(context()))
        try store.save("sk_test_key", for: elevenLabs)
        await settle()
        cache.invalidate() // A start.
        XCTAssertNotNil(plan(context()))
        store.delete(for: elevenLabs)
        await settle()
        cache.invalidate()
        XCTAssertNil(plan(context()))
    }
}
