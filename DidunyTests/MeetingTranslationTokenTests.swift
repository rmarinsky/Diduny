import CryptoKit
@testable import Diduny
import XCTest

/// MEET-5: the saved text of a Translate meeting comes from a per-batch filter with fallbacks, so its session must
/// stay per message; a meeting's Translate field filters per message before its batches merge.
@MainActor
final class MeetingTranslationTokenTests: XCTestCase {
    /// SHA-256 over `finalTranscriptText` after every message of `filterMessages()`, recorded before MEET-5.
    static let filterGoldenSHA256 = "41a6f23900eca4e16e63c1d10a96266081ef00a88f28736ae8004e2295643d37"

    /// 200 messages: originals only, translations only, both, no status, status "none", target-language tokens.
    static func filterMessages(seed: UInt64 = 5) -> [[RealtimeToken]] {
        var random = MeetingReplayGenerator.Random(state: seed)
        var clock = 0
        func word(_ list: [String]) -> String { list[random.int(0...(list.count - 1))] }
        func make(_ count: Int, status: () -> String?, language: () -> String?, ukrainian: Bool) -> [RealtimeToken] {
            let speaker: String? = random.chance(10) ? nil : String(random.int(1...2))
            return (0..<count).map { _ in
                clock += 250
                return RealtimeToken(text: " " + word(ukrainian ? MeetingReplayGenerator.ukrainian : MeetingReplayGenerator.english),
                                     isFinal: random.chance(70), speaker: speaker, startMs: clock,
                                     language: language(), translationStatus: status())
            }
        }
        let translated = ["translation", "translated", " Translation ", "TARGET", "output", "translated_text"]
        return (0..<200).map { index in
            let count = random.int(1...4)
            switch index % 6 {
            case 0: // Originals only.
                return make(count, status: { "original" }, language: { "en" }, ukrainian: false)
            case 1: // Translations only.
                return make(count, status: { translated[random.int(0...(translated.count - 1))] }, language: { "uk" }, ukrainian: true)
            case 2: // Both, in the stream's order.
                return make(count, status: { "original" }, language: { "en" }, ukrainian: false)
                    + make(random.int(1...3), status: { "translation" }, language: { "uk" }, ukrainian: true)
            case 3: // No usable status: kept as they are.
                return make(count, status: { random.chance(50) ? nil : "  " }, language: { random.chance(50) ? "en" : nil }, ukrainian: false)
            case 4: // Status "none" (speech already in the target language): the target-language fallback.
                return make(count, status: { "none" }, language: { random.chance(50) ? "uk" : "en" }, ukrainian: true)
            default: // A status, nothing translated, some target-language tokens.
                return make(count, status: { "original" }, language: { random.chance(50) ? " UK" : "uk" }, ukrainian: true)
            }
        }
    }

    private static func savedText(
        _ messages: [[RealtimeToken]], hash: inout SHA256,
        filter: ([RealtimeToken]) -> [RealtimeToken] = { AppDelegate.filterMeetingTranslatedTokens($0, targetLanguage: "uk") }
    ) -> String {
        let store = LiveTranscriptStore()
        for message in messages {
            // As `applyTokens` of a Translate meeting: the filter per batch, an empty result skipped.
            let translated = filter(message)
            if !translated.isEmpty { store.processTokens(translated) }
            hash.update(data: Data(store.finalTranscriptText.utf8))
        }
        return store.finalTranscriptText
    }

    private static func hex(_ hash: SHA256) -> String {
        hash.finalize().map { String(format: "%02x", $0) }.joined()
    }

    // MARK: - C1

    func testFilterPerMessageGolden() {
        var hash = SHA256()
        let text = Self.savedText(Self.filterMessages(), hash: &hash)
        let digest = Self.hex(hash)
        print("[MEET-5 golden] chars=\(text.count) sha256=\(digest)")
        XCTAssertFalse(text.isEmpty)
        XCTAssertEqual(digest, Self.filterGoldenSHA256, "captured on the code before MEET-5")
    }

    /// The method `applyTokens` calls gives the same text: it reads the meeting's target language.
    func testInstanceFilterMatchesTheGolden() {
        let delegate = AppDelegate()
        delegate.activeMeetingTranslationTargetLanguage = "uk"
        var hash = SHA256()
        _ = Self.savedText(Self.filterMessages(), hash: &hash, filter: delegate.filterMeetingTranslatedTokens)
        XCTAssertEqual(Self.hex(hash), Self.filterGoldenSHA256)
    }

    /// Why a Translate meeting's session is not coalesced: merging before the filter changes the saved text.
    func testMergingBeforeTheFilterChangesTheText() {
        let noStatus = [RealtimeToken(text: " alpha", isFinal: true, speaker: "1", startMs: 1000)]
        let withStatus = [
            RealtimeToken(text: " beta", isFinal: true, speaker: "1", startMs: 2000, language: "en", translationStatus: "original"),
            RealtimeToken(text: " альфа", isFinal: true, speaker: "1", startMs: 2000, language: "uk", translationStatus: "translation"),
        ]
        var perMessageHash = SHA256(), mergedHash = SHA256()
        let perMessage = Self.savedText([noStatus, withStatus], hash: &perMessageHash)
        let merged = Self.savedText([noStatus + withStatus], hash: &mergedHash)
        XCTAssertTrue(perMessage.contains("alpha"))
        XCTAssertFalse(merged.contains("alpha"), "the merged batch has a translation, so the no-status words drop")
        XCTAssertNotEqual(perMessage, merged)

        // The same over the whole stream, merged in pairs.
        let messages = Self.filterMessages()
        let pairs = stride(from: 0, to: messages.count, by: 2).map { messages[$0] + (messages.indices.contains($0 + 1) ? messages[$0 + 1] : []) }
        var a = SHA256(), b = SHA256()
        XCTAssertNotEqual(Self.savedText(messages, hash: &a), Self.savedText(pairs, hash: &b))
    }

    // MARK: - The fix

    /// 500 messages: originals, translations, both, no status, finals and snapshot non-finals, in random order.
    private func messages(seed: UInt64 = 11) -> [[RealtimeToken]] {
        var random = MeetingReplayGenerator.Random(state: seed)
        let statuses: [String?] = [nil, "original", "translation", "translated", "none", "", " Translation "]
        var clock = 0
        return (0..<500).map { index in
            let speaker: String? = random.chance(5) ? nil : String(random.int(1...3))
            return (0..<random.int(0...5)).map { offset in
                clock += 300
                let word = MeetingReplayGenerator.english[random.int(0...(MeetingReplayGenerator.english.count - 1))]
                return RealtimeToken(text: (offset == 0 && index % 11 == 0 ? "" : " ") + word, isFinal: random.chance(60), speaker: speaker,
                                     startMs: clock, language: random.chance(50) ? "uk" : "en",
                                     translationStatus: statuses[random.int(0...(statuses.count - 1))])
            }
        }
    }

    /// 4.1: a meeting's Translate field filters each message (`preprocess`), then its batches merge in the
    /// session's coalescer; the saved text, the word count and the provisional line equal per-message delivery.
    func testTranslateFieldCoalescedEqualsPerMessage() async {
        let perMessage = LiveTranscriptStore()
        let merged = LiveTranscriptStore()
        // A long interval: only `flushNow` delivers, at the random points below.
        let coalescer = RealtimeTokenCoalescer(interval: .seconds(60)) { events in
            for case let .tokens(tokens) in events { merged.processTokens(tokens) }
        }
        var random = MeetingReplayGenerator.Random(state: 3)
        var flushes = 0
        for message in messages() {
            let tokens = message.filter(TranslateMeetingTranscript.isTranslated)
            if !tokens.isEmpty { perMessage.processTokens(tokens) }
            coalescer.add(tokens)
            if random.chance(15) {
                await coalescer.flushNow()
                flushes += 1
                XCTAssertEqual(merged.finalTranscriptText, perMessage.finalTranscriptText)
                XCTAssertEqual(merged.wordCount, perMessage.wordCount)
                XCTAssertEqual(merged.provisionalText, perMessage.provisionalText)
            }
        }
        await coalescer.flushNow()
        XCTAssertGreaterThan(flushes, 30)
        XCTAssertFalse(perMessage.finalTranscriptText.isEmpty)
        XCTAssertEqual(merged.finalTranscriptText, perMessage.finalTranscriptText)
        XCTAssertEqual(merged.wordCount, perMessage.wordCount)
        XCTAssertEqual(merged.provisionalText, perMessage.provisionalText)
        XCTAssertEqual(merged.provisionalSpeaker, perMessage.provisionalSpeaker)
    }
}
