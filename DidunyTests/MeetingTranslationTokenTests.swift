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

    /// 4.2: the panel's merge is `RealtimeTokenCoalescer`'s: per run, every final in order, then the last
    /// message's non-finals. (Compared with the rule, not with a second coalescer: `RealtimeTokenCoalescer`'s
    /// cancelled timer still delivers, so its run borders move by timing.)
    func testMainActorCoalescerMergesLikeTheSessionCoalescer() {
        var panelRuns: [[String]] = []
        var expected: [[String]] = []
        var finals: [String] = [], nonFinals: [String] = [], open = false
        let panel = MainActorTokenCoalescer(interval: .seconds(60)) { panelRuns.append($0.map(\.text)) }
        var random = MeetingReplayGenerator.Random(state: 7)
        func close() {
            if open { expected.append(finals + nonFinals) }
            finals = []; nonFinals = []; open = false
        }
        for message in messages() {
            panel.add(message)
            if !message.isEmpty {
                finals += message.filter(\.isFinal).map(\.text)
                nonFinals = message.filter { !$0.isFinal }.map(\.text)
                open = true
            }
            if random.chance(20) {
                panel.flush()
                close()
            }
        }
        panel.flush()
        close()
        XCTAssertGreaterThan(panelRuns.count, 50)
        XCTAssertEqual(panelRuns, expected)
    }

    /// 4.2: the Translate meeting panel fed merged runs: the committed turns equal per-message delivery at every
    /// flush; the provisional turns too, unless the run's last message has only empty-text non-finals (spec 2.3).
    func testOverlayCoalescedEqualsPerMessageAtFlushPoints() {
        let pair = TranslationLanguagePair(languageA: "en", languageB: "uk")
        var perMessage = TranslateMeetingTranscript(pair: pair)
        var merged = TranslateMeetingTranscript(pair: pair)
        let panel = MainActorTokenCoalescer(interval: .seconds(60)) { merged.process($0) }
        var random = MeetingReplayGenerator.Random(state: 13)
        var checked = 0, provisionalChecked = 0
        var lastMessage: [RealtimeToken] = []
        func shape(_ turns: [TranslateMeetingTurn]) -> [String] {
            // Provisional ids count the committed turns at the token's place in its batch, and a merged run
            // carries its finals first: compare the content.
            turns.map { "\($0.speaker ?? "-")|\($0.spokenLanguage ?? "-")|\($0.shownLanguage ?? "-")|\($0.original)|\($0.translation)" }
        }
        for message in messages() {
            perMessage.process(message)
            panel.add(message)
            if !message.isEmpty { lastMessage = message }
            if random.chance(20) {
                panel.flush()
                checked += 1
                XCTAssertEqual(merged.committed, perMessage.committed)
                if lastMessage.contains(where: { !$0.isFinal && !$0.text.isEmpty }) || !lastMessage.contains(where: { !$0.isFinal }) {
                    provisionalChecked += 1
                    XCTAssertEqual(shape(merged.provisional), shape(perMessage.provisional))
                }
            }
        }
        panel.flush()
        XCTAssertEqual(merged.committed, perMessage.committed)
        XCTAssertGreaterThan(checked, 50)
        XCTAssertGreaterThan(provisionalChecked, 40)
        XCTAssertFalse(perMessage.committed.isEmpty)
    }

    /// 4.2: 200 messages within about a second reach the panel in a dozen updates, not 200.
    func testFlushCount() async throws {
        var flushes = 0
        var words = 0
        let panel = MainActorTokenCoalescer { flushes += 1; words += $0.count }
        let start = ContinuousClock.now
        for index in 0 ..< 200 {
            panel.add([RealtimeToken(text: " w\(index)", isFinal: true)])
            try await Task.sleep(for: .milliseconds(5))
        }
        let elapsed = ContinuousClock.now - start
        try await Task.sleep(for: .milliseconds(250))
        let seconds = Double(elapsed.components.seconds) + Double(elapsed.components.attoseconds) / 1e18
        XCTAssertEqual(words, 200)
        // ≤ 12 for one second; a busy test machine stretches the second, so the bound follows the clock.
        XCTAssertLessThanOrEqual(flushes, Int((seconds / 0.1).rounded(.up)) + 2)
        XCTAssertLessThan(flushes, 50)
    }

    /// 4.2: Cancel drops what waits; nothing is delivered later.
    func testDiscardDropsPending() async throws {
        var flushes = 0
        let panel = MainActorTokenCoalescer(interval: .milliseconds(50)) { _ in flushes += 1 }
        panel.add([RealtimeToken(text: " a", isFinal: true), RealtimeToken(text: " b", isFinal: false)])
        panel.discard()
        try await Task.sleep(for: .milliseconds(100))
        panel.flush()
        XCTAssertEqual(flushes, 0)
        panel.add([RealtimeToken(text: " c", isFinal: true)])
        panel.flush()
        XCTAssertEqual(flushes, 1)
    }

    // MARK: - Controller order (4.2)

    private final class Order {
        var log: [String] = []
        var sessions: [MeetingEngineControllerTests.FakeSession] = []
    }

    private func controller(_ order: Order, start: MeetingEngineTarget = .live(.didunyCloud)) -> MeetingEngineController {
        MeetingEngineController(start: start, afterStopEngine: .parakeet, environment: .init(
            readFrame: { 100 }, elapsed: { 10 }, turns: { 0 }, finalText: { "" },
            readiness: { _ in nil },
            makeSession: { _, callbacks in
                let session = MeetingEngineControllerTests.FakeSession(callbacks: callbacks)
                order.sessions.append(session)
                return session
            },
            applyTokens: { _ in order.log.append("tokens") },
            applyStatus: { _ in }, applyError: { _ in },
            closeTurn: { order.log.append("closeTurn") },
            didCut: { _ in }, didChange: { _ in },
            flushOverlay: { order.log.append("flush finished=\(order.sessions.map(\.finished))") },
            dropOverlay: { order.log.append("drop") }
        ))
    }

    private func settle() async {
        for _ in 0 ..< 50 { await Task.yield() }
    }

    /// Stop: the panel's queue is delivered after the engine finished and before `shutdown` returns, so before
    /// `stopMeetingTranslationRecording` reads the text or the panel shows the result.
    func testStopFlushesThePanelAfterTheEngineFinished() async {
        let order = Order()
        let controller = controller(order)
        await controller.startInitial(wait: true)
        order.sessions[0].callbacks.tokens([.tokens([RealtimeToken(text: "a", isFinal: true)])])
        await controller.shutdown(finalize: true)
        XCTAssertEqual(order.log, ["tokens", "flush finished=[1]"])
    }

    /// A switch: the old engine's queued panel tokens land before its turn closes.
    func testSwitchFlushesThePanelBeforeTheTurnCloses() async {
        let order = Order()
        let controller = controller(order)
        await controller.startInitial(wait: true)
        controller.click(.live(.elevenLabs))
        await settle()
        XCTAssertEqual(order.sessions.count, 2)
        XCTAssertEqual(order.log, ["flush finished=[1, 0]", "closeTurn"])
    }

    /// Cancel drops the queue; nothing is flushed.
    func testCancelDropsThePanelQueue() async {
        let order = Order()
        let controller = controller(order)
        await controller.startInitial(wait: true)
        await controller.shutdown(finalize: false)
        XCTAssertEqual(order.log, ["drop"])
    }
}
