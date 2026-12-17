import AppKit
@testable import Diduny
import Foundation
import Testing

/// MEET-2: readiness answers are probed once and dropped on the right events.
@MainActor
struct EngineReadinessCacheTests {
    final class Probe: EngineReadinessSource {
        var calls: [EngineID] = []
        var answer: EngineReadiness = .ready
        func readiness(of engine: EngineID) -> EngineReadiness {
            calls.append(engine)
            return answer
        }
    }

    final class Clock {
        var now = Date(timeIntervalSince1970: 1_000_000)
    }

    @Test func oneProbeForManyReads() {
        let probe = Probe()
        let cache = EngineReadinessCache(base: { probe }, observe: false)
        for _ in 0 ..< 100 { _ = cache.readiness(of: .elevenLabs) }
        #expect(probe.calls == [.elevenLabs])
    }

    @Test func invalidateProbesAgainAndBumpsRevision() {
        let probe = Probe()
        let cache = EngineReadinessCache(base: { probe }, observe: false)
        _ = cache.readiness(of: .parakeet)
        let revision = cache.revision
        cache.invalidate()
        probe.answer = .unsupportedHardware
        #expect(cache.readiness(of: .parakeet) == .unsupportedHardware)
        #expect(probe.calls.count == 2)
        #expect(cache.revision == revision + 1)
    }

    @Test func keyChangeNoticeDropsAnswers() async {
        let probe = Probe()
        var keyReads = 0
        let cache = EngineReadinessCache(base: { probe }, hasKey: { _ in keyReads += 1; return true }, observe: true)
        _ = cache.readiness(of: .elevenLabs)
        _ = cache.hasKey(for: "elevenlabs")
        NotificationCenter.default.post(name: ProviderKeyStore.didChange, object: nil)
        await Task.yield()
        _ = cache.readiness(of: .elevenLabs)
        _ = cache.hasKey(for: "elevenlabs")
        #expect(probe.calls.count == 2)
        #expect(keyReads == 2)
    }

    @Test func answersExpireAfterSixtySecondsWithoutARevisionChange() {
        let probe = Probe()
        let clock = Clock()
        let cache = EngineReadinessCache(base: { probe }, now: { clock.now }, observe: false)
        _ = cache.readiness(of: .whisper)
        let revision = cache.revision
        clock.now += 59
        _ = cache.readiness(of: .whisper)
        #expect(probe.calls.count == 1)
        clock.now += 2
        _ = cache.readiness(of: .whisper)
        #expect(probe.calls.count == 2)
        #expect(cache.revision == revision)
    }

    @Test func appleLanguageChangeProbesOnlyApple() {
        let probe = Probe()
        var language = "uk"
        let cache = EngineReadinessCache(base: { probe }, appleLanguage: { language }, observe: false)
        _ = cache.readiness(of: .appleSpeech)
        _ = cache.readiness(of: .elevenLabs)
        language = "de"
        _ = cache.readiness(of: .appleSpeech)
        _ = cache.readiness(of: .elevenLabs)
        #expect(probe.calls == [.appleSpeech, .elevenLabs, .appleSpeech])
    }

    @Test func keyStorePostsOnSaveAndDelete() throws {
        final class Memory: AuthTokenStore, @unchecked Sendable {
            var values: [String: String] = [:]
            func save(key: String, value: String) throws { values[key] = value }
            func read(key: String) -> String? { values[key] }
            func delete(key: String) { values[key] = nil }
        }
        let store = ProviderKeyStore(backend: Memory())
        var posts = 0
        let token = NotificationCenter.default.addObserver(forName: ProviderKeyStore.didChange, object: store, queue: nil) { _ in posts += 1 }
        defer { NotificationCenter.default.removeObserver(token) }
        try store.save("sk_TEST", for: "elevenlabs")
        store.delete(for: "elevenlabs")
        #expect(posts == 2)
    }

    // MARK: Consumers (phase 7)

    @Test func parakeetDownloadAndDeleteDropTheSharedAnswers() async {
        let controller = ParakeetModelController(isSupportedHardware: true, isDownloaded: { false },
                                                 load: { _ in }, remove: {})
        let start = EngineReadinessCache.shared.revision
        controller.download()
        await controller.pendingWork?.value
        #expect(EngineReadinessCache.shared.revision > start, "a finished download drops readiness")
        let afterDownload = EngineReadinessCache.shared.revision
        controller.delete()
        await controller.pendingWork?.value
        #expect(EngineReadinessCache.shared.revision > afterDownload, "a delete drops readiness")
    }
}
