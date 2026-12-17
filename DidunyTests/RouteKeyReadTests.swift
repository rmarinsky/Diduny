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

    // MARK: - The fix

    /// A start drops the answers; then routing asks 20 times (context, readiness, plan, route): one Keychain
    /// read of key presence. Creating the ElevenLabs service still reads the key itself.
    func test_oneDictationStartReadsKeyPresenceOnce() throws {
        let store = keyStore!
        try store.save("sk_test_key", for: elevenLabs)
        let suite = try XCTUnwrap(UserDefaults(suiteName: "test.\(UUID().uuidString)"))
        let modes = ModeDefaults(defaults: suite)
        modes.apply([.engine(.dictation, JobProviderSelection(providerID: elevenLabs, modelID: ElevenLabsProvider.realtimeModelID))])
        let cache = EngineReadinessCache(hasKey: { store.hasKey(for: $0) }, observe: false)
        keychain.resetCounts()
        cache.invalidate() // The start.
        for _ in 0 ..< 20 {
            let context = AppDelegate.routingContext(hasKey: cache.hasKey(for:), signedIn: true)
            XCTAssertNotNil(plan(context))
            XCTAssertEqual(cache.readiness(of: .elevenLabs), .ready)
            let route = RunTimeRouting.route(job: .dictation, defaults: modes, readiness: cache,
                                             whisper: .init(downloaded: [], selected: nil), signedIn: true)
            XCTAssertEqual(route.engine, .elevenLabs)
        }
        XCTAssertEqual(keychain.reads, 1)
        XCTAssertNotNil(store.key(for: elevenLabs)) // The live service's key.
        XCTAssertEqual(keychain.reads, 2)
    }

    /// No key: the live source answers "needs a key" from the same single read.
    func test_missingKeyIsOneReadAndNeedsKey() {
        let store = keyStore!
        let cache = EngineReadinessCache(hasKey: { store.hasKey(for: $0) }, observe: false)
        XCTAssertEqual(cache.readiness(of: .elevenLabs), .needsKey)
        XCTAssertFalse(cache.hasKey(for: elevenLabs))
        XCTAssertEqual(keychain.reads, 1)
    }

    func test_saveInvalidatesWithoutRefresh() async throws {
        let store = keyStore!
        let cache = EngineReadinessCache(hasKey: { store.hasKey(for: $0) }, observe: true)
        XCTAssertFalse(cache.hasKey(for: elevenLabs))
        try store.save("sk_test_key", for: elevenLabs)
        await settle()
        XCTAssertTrue(cache.hasKey(for: elevenLabs))
        XCTAssertEqual(AppDelegate.routingContext(hasKey: cache.hasKey(for:), signedIn: false).providersWithKey, [elevenLabs])
    }

    /// Removed outside the app (Keychain Access, the other build): seen at the next start.
    func test_externalRemovalSeenAfterRefresh() async throws {
        let store = keyStore!
        let cache = EngineReadinessCache(hasKey: { store.hasKey(for: $0) }, observe: true)
        try store.save("sk_test_key", for: elevenLabs)
        await settle()
        XCTAssertTrue(cache.hasKey(for: elevenLabs))
        keychain.delete(key: ProviderKeyStore.account(for: elevenLabs))
        XCTAssertTrue(cache.hasKey(for: elevenLabs), "no start yet")
        cache.invalidate()
        XCTAssertFalse(cache.hasKey(for: elevenLabs))
        XCTAssertEqual(cache.readiness(of: .elevenLabs), .needsKey)
    }
}
