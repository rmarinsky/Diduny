@testable import Diduny
import XCTest

/// DICT-1: the gate reads each sample once and stops reading after the no-speech timeout.
final class IncrementalSpeechDetectorTests: XCTestCase {
    private func pcm(_ samples: [Int16]) -> Data {
        samples.withUnsafeBufferPointer { Data(buffer: $0) }
    }

    private func tone(_ count: Int, amplitude: Int16 = 8000) -> [Int16] {
        (0 ..< count).map { $0 % 2 == 0 ? amplitude : -amplitude }
    }

    func test_workPerAppendIsBoundedByChunk() {
        var detector = IncrementalSpeechDetector()
        let chunk = Data(count: 3200)
        for _ in 0 ..< 150 {
            XCTAssertFalse(detector.append(chunk))
        }
        XCTAssertEqual(detector.samplesAnalysed, 150 * 1600)
    }

    func test_oddByteCarry() {
        let data = pcm(tone(4000))
        var whole = IncrementalSpeechDetector()
        let expected = whole.append(data)
        XCTAssertTrue(expected)

        var split = IncrementalSpeechDetector()
        var result = false
        var offset = 0
        for size in [3, 1, 4, 7, 1, 1, 5] where offset < data.count {
            result = split.append(data.subdata(in: offset ..< min(offset + size, data.count)))
            offset += size
        }
        result = split.append(data.subdata(in: offset ..< data.count))
        XCTAssertEqual(result, expected)
        XCTAssertEqual(split.voicedFrames, whole.voicedFrames)
        XCTAssertEqual(split.longestRun, whole.longestRun)
        XCTAssertEqual(split.samplesAnalysed, whole.samplesAnalysed)
    }

    func test_matchesWholeBufferCheckAtEveryLength() {
        // Speech starts after 100 ms of silence; compare after every 50-sample step, partial frames included.
        let samples = [Int16](repeating: 0, count: 1600) + tone(4000)
        var detector = IncrementalSpeechDetector()
        var all = Data()
        for start in stride(from: 0, to: samples.count, by: 50) {
            let piece = pcm(Array(samples[start ..< min(start + 50, samples.count)]))
            all.append(piece)
            XCTAssertEqual(detector.append(piece), AudioSpeechDetector.hasSpeech(inPCM16: all), "at \(start)")
        }
    }

    func test_afterTimeoutGateStaysClosed() {
        // 16 s of silence then speech, 3 200-byte chunks: the timeout comes at 15 s; the speech after it is not read.
        let gate = RealtimeSpeechGate()
        let silence = Data(count: 16 * 32000)
        let speech = pcm(tone(16000))
        var all = silence
        all.append(speech)
        var timeoutAt: Int?
        var index = 0
        var offset = 0
        while offset < all.count {
            let chunk = all.subdata(in: offset ..< min(offset + 3200, all.count))
            let released = gate.append(chunk)
            if gate.consumeNoSpeechTimeout() { timeoutAt = index }
            if timeoutAt != nil {
                XCTAssertTrue(released.isEmpty, "append \(index) after the timeout released audio")
            }
            offset += 3200
            index += 1
        }
        XCTAssertNotNil(timeoutAt)
    }

    func test_performance() {
        let chunk = Data(count: 3200)
        measure(metrics: [XCTCPUMetric(), XCTClockMetric()]) {
            let gate = RealtimeSpeechGate()
            for _ in 0 ..< 150 {
                _ = gate.append(chunk)
            }
        }
    }
}
