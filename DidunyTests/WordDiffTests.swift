@testable import Diduny
import XCTest

final class WordDiffTests: XCTestCase {
    func testIdenticalTextHasNoDifference() {
        let result = WordDiff.compare("Нагадай мені завтра", reference: "Нагадай мені завтра")
        XCTAssertEqual(result.rate, 0)
        XCTAssertEqual(result.ops, [.equal("Нагадай"), .equal("мені"), .equal("завтра")])
    }

    func testNothingIsNormalised() {
        // Case, punctuation and apostrophe variants all count as differences.
        let result = WordDiff.compare("п’ятниці, Fly", reference: "п'ятниці fly.")
        XCTAssertEqual(result.ops, [
            .substituted(word: "п’ятниці,", reference: "п'ятниці"),
            .substituted(word: "Fly", reference: "fly."),
        ])
        XCTAssertEqual(result.rate, 1)
    }

    func testMissingAndInsertedWords() {
        let result = WordDiff.compare("логи на сервері", reference: "перевірити логи на")
        XCTAssertEqual(result.ops, [.missing("перевірити"), .equal("логи"), .equal("на"), .inserted("сервері")])
        XCTAssertEqual(result.rate, 2.0 / 3.0, accuracy: 0.0001)
    }

    func testEmptyReference() {
        XCTAssertEqual(WordDiff.compare("", reference: "").rate, 0)
        XCTAssertEqual(WordDiff.compare("щось", reference: "").rate, 1)
    }

    func testRunSummaryUsesReferenceAndVotes() {
        let clip = UUID()
        var run = BenchmarkRun(
            language: "uk",
            clips: [.init(id: clip, title: "c", durationSeconds: 10, createdAt: Date())],
            engines: [.init(id: "diduny", name: "Diduny", kind: .cloud), .init(id: "parakeet-v3", name: "Parakeet V3", kind: .local)],
            referenceEngineID: "diduny"
        )
        run.cells[BenchmarkRun.key(clip, "diduny")] = .init(text: "a b c d", seconds: 1)
        run.cells[BenchmarkRun.key(clip, "parakeet-v3")] = .init(text: "a b x d", seconds: 0.2, loadSeconds: 0.5)
        run.votes[clip] = "parakeet-v3"

        XCTAssertNil(run.summary(for: "diduny").rate)
        let parakeet = run.summary(for: "parakeet-v3")
        XCTAssertEqual(parakeet.rate ?? -1, 0.25, accuracy: 0.0001)
        XCTAssertEqual(parakeet.loadSeconds, 0.5)
        XCTAssertEqual(parakeet.votes, 1)

        run.referenceEngineID = "parakeet-v3"
        XCTAssertEqual(run.summary(for: "diduny").rate ?? -1, 0.25, accuracy: 0.0001)
    }

    func testRelaxedModeIgnoresCaseAndPunctuationButKeepsOriginalWords() {
        let result = WordDiff.compare("Ну, Блять — офігеть.", reference: "Ну блять офігеть", strict: false)
        XCTAssertEqual(result.ops, [.equal("Ну,"), .equal("Блять"), .equal("офігеть.")])
        XCTAssertEqual(result.rate, 0)
        XCTAssertEqual(result.referenceWords, 3)
    }

    func testRelaxedModeStillCountsRealWordChanges() {
        let result = WordDiff.compare("всі пл-реквести", reference: "Всі пул-реквести,", strict: false)
        XCTAssertEqual(result.ops, [.equal("всі"), .substituted(word: "пл-реквести", reference: "пул-реквести,")])
        XCTAssertEqual(result.errors, 1)
    }

    // SMALL-3 safety net: the two-row count equals what `compare` reports, on seeded random word lists.
    func test_errorCountEqualsCompareOnRandomLists() {
        var rng = SeededGenerator(seed: 0x5EED_0003)
        let vocabulary = ["так", "Так,", "ні", "ні.", "привіт", "—", "Fly", "fly", "a", "b", "п’ятниці", "п'ятниці"]
        func text() -> String {
            (0 ..< Int.random(in: 0 ... 9, using: &rng)).map { _ in vocabulary.randomElement(using: &rng)! }
                .joined(separator: " ")
        }
        for _ in 0 ..< 500 {
            let hypothesis = text(), reference = text()
            for strict in [true, false] {
                let full = WordDiff.compare(hypothesis, reference: reference, strict: strict)
                let count = WordDiff.errorCount(hypothesis, reference: reference, strict: strict)
                XCTAssertEqual(count.referenceWords, full.referenceWords, "\(hypothesis) | \(reference)")
                if full.referenceWords > 0 {
                    XCTAssertEqual(count.errors, full.errors, "\(hypothesis) | \(reference) strict \(strict)")
                }
            }
        }
    }

    func test_errorCountOfAnEmptyReferenceIsTheHypothesisLength() {
        XCTAssertEqual(WordDiff.errorCount("a b", reference: "").errors, 2)
        XCTAssertEqual(WordDiff.errorCount("", reference: "a b").errors, 2)
        XCTAssertEqual(WordDiff.errorCount("", reference: "").errors, 0)
    }
}

/// SplitMix64, so the random lists are the same on every run.
private struct SeededGenerator: RandomNumberGenerator {
    var state: UInt64
    init(seed: UInt64) { state = seed }
    mutating func next() -> UInt64 {
        state &+= 0x9E37_79B9_7F4A_7C15
        var z = state
        z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
        z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
        return z ^ (z >> 31)
    }
}
