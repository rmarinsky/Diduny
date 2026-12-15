@testable import Diduny
import Foundation
import Testing

/// Cloud limit used up at Start or during a recording: which engine runs, and what the panel says.
@MainActor
@Suite("Cloud limit fallback")
struct QuotaFallbackTests {
    let modes = ModeDefaults(defaults: UserDefaults(suiteName: "test.\(UUID().uuidString)")!)
    let turbo = WhisperModelManager.WhisperModel.recommendedName

    static func usage(remainingMs: Int, unlimited: Bool = false) -> UsageResponse {
        UsageResponse(isWhitelisted: false, usedHours: 2, limitHours: 2, remainingHours: Double(remainingMs) / 3_600_000,
                      usedMs: 7_200_000, limitMs: 7_200_000, remainingMs: remainingMs, isUnlimited: unlimited)
    }

    func offline(_ readiness: FakeEngineReadinessSource, downloaded: Set<String> = []) -> EngineID? {
        QuotaFallback.offlineEngine(defaults: modes, readiness: readiness,
                                    whisper: .init(downloaded: downloaded, selected: nil))
    }

    @Test("Used up only when signed in and the fetched usage has no time left")
    func usedUp() {
        #expect(QuotaFallback.isUsedUp(signedIn: true, usage: Self.usage(remainingMs: 0)))
        #expect(!QuotaFallback.isUsedUp(signedIn: true, usage: Self.usage(remainingMs: 60_000)))
        #expect(!QuotaFallback.isUsedUp(signedIn: true, usage: Self.usage(remainingMs: 0, unlimited: true)))
        #expect(!QuotaFallback.isUsedUp(signedIn: true, usage: nil))
        #expect(!QuotaFallback.isUsedUp(signedIn: false, usage: Self.usage(remainingMs: 0)))
    }

    @Test("Used up with an engine on this Mac: that engine runs, in the app's order")
    func usedUpGoesOffline() {
        let parakeetReady = FakeEngineReadinessSource()
        #expect(QuotaFallback.decide(engine: .didunyCloud, usedUp: true, offline: offline(parakeetReady))
            == .offline(.parakeet))

        let noParakeet = FakeEngineReadinessSource([.parakeet: .notDownloaded(bytes: 1)])
        #expect(QuotaFallback.decide(engine: .didunyCloud, usedUp: true, offline: offline(noParakeet, downloaded: [turbo]))
            == .offline(.whisper))

        let appleOnly = FakeEngineReadinessSource([.parakeet: .notDownloaded(bytes: 1)])
        #expect(QuotaFallback.decide(engine: .didunyCloud, usedUp: true, offline: offline(appleOnly)) == .offline(.appleSpeech))
    }

    @Test("Used up with nothing on this Mac: the panel says so and offers the download")
    func usedUpWithoutOfflineEngine() {
        let nothing = FakeEngineReadinessSource([.parakeet: .notDownloaded(bytes: 1), .appleSpeech: .unavailable])
        let decision = QuotaFallback.decide(engine: .didunyCloud, usedUp: true, offline: offline(nothing))
        #expect(decision == .noOfflineEngine)
        #expect(QuotaFallback.notice(for: decision, canDownloadParakeet: true)?.link == .downloadParakeet)
        #expect(QuotaFallback.notice(for: decision, canDownloadParakeet: false)?.link == .plans)
    }

    @Test("Quota left, unknown, or another engine: nothing changes and the panel shows no line")
    func keepsCloud() {
        #expect(QuotaFallback.decide(engine: .didunyCloud, usedUp: false, offline: .parakeet) == .keep)
        #expect(QuotaFallback.decide(engine: .whisper, usedUp: true, offline: .parakeet) == .keep)
        #expect(QuotaFallback.notice(for: .keep, canDownloadParakeet: true) == nil)
    }

    @Test("Going offline names the engine and links to the plans")
    func offlineNotice() {
        let notice = QuotaFallback.notice(for: .offline(.parakeet), canDownloadParakeet: true)
        #expect(notice?.link == .plans)
        #expect(notice?.message.contains(MeetingPanelState.name(.parakeet)) == true)
    }
}
