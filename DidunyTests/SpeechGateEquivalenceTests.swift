@testable import Diduny
import XCTest

/// DICT-1 safety net. `ReferenceGate` is the speech gate as it was before DICT-1: every append analyses the
/// whole pending buffer with `AudioSpeechDetector.hasSpeech(inPCM16:)`. The production `RealtimeSpeechGate`
/// must return the same chunks and the same timeout flag on every append up to and including the timeout append.
final class SpeechGateEquivalenceTests: XCTestCase {
    // MARK: Oracle

    private struct Step: Equatable {
        let released: [Data]
        let timedOut: Bool
    }

    /// Today's algorithm, verbatim, with the concatenation built here.
    private final class ReferenceGate {
        private var buffer: PreConnectAudioBuffer
        private var chunks: [Data] = []
        private var isOpen = false
        private var didReport = false

        init(maxBytes: Int) { buffer = PreConnectAudioBuffer(maxBytes: maxBytes) }

        func append(_ data: Data) -> Step {
            guard !data.isEmpty else { return Step(released: [], timedOut: false) }
            if isOpen { return Step(released: [data], timedOut: false) }
            buffer.append(data)
            chunks.append(data)
            while chunks.count > buffer.count { chunks.removeFirst() }
            var all = Data()
            all.reserveCapacity(buffer.totalBytes)
            for chunk in chunks { all.append(chunk) }
            if AudioSpeechDetector.hasSpeech(inPCM16: all) {
                isOpen = true
                let released = chunks
                chunks.removeAll()
                buffer.removeAll()
                return Step(released: released, timedOut: false)
            }
            if buffer.didOverflow, !didReport {
                didReport = true
                return Step(released: [], timedOut: true)
            }
            return Step(released: [], timedOut: false)
        }
    }

    // MARK: Fixtures (16 kHz mono Int16, deterministic)

    /// 64-bit LCG, so the data is the same on every machine.
    private struct LCG {
        var state: UInt64
        mutating func next() -> UInt64 {
            state = state &* 6_364_136_223_846_793_005 &+ 1_442_695_040_888_963_407
            return state
        }

        /// Uniform in 0 ..< 1.
        mutating func unit() -> Double { Double(next() >> 11) / Double(1 << 53) }
        mutating func int(_ range: ClosedRange<Int>) -> Int { range.lowerBound + Int(next() >> 33) % (range.count) }
    }

    private static let rate = 16000

    private static func silence(_ seconds: Int) -> [Int16] { [Int16](repeating: 0, count: seconds * rate) }

    private static func noise(_ seconds: Int, amplitude: Double, seed: UInt64) -> [Int16] {
        var lcg = LCG(state: seed)
        return (0 ..< seconds * rate).map { _ in Int16(clamping: Int((lcg.unit() * 2 - 1) * amplitude * 32767)) }
    }

    private static func fixtureURL(_ name: String) -> URL {
        URL(fileURLWithPath: #filePath).deletingLastPathComponent().appendingPathComponent("Fixtures/\(name)")
    }

    private static func decoded(_ name: String) throws -> [Int16] {
        let samples = try AudioConverter.convertToWhisperFormat(audioData: Data(contentsOf: fixtureURL(name)))
        return samples.map { Int16(clamping: Int($0 * 32767)) }
    }

    private static func pcm(_ samples: [Int16]) -> Data {
        samples.withUnsafeBufferPointer { Data(buffer: $0) }
    }

    private static func fixtures() throws -> [(name: String, data: Data)] {
        let speech = try decoded("speech-tts.m4a")
        let lowNoise10 = noise(10, amplitude: 0.001, seed: 2)
        return try [
            ("silence20s", pcm(silence(20))),
            ("lowNoise20s", pcm(noise(20, amplitude: 0.001, seed: 1))),
            ("loudNoise20s", pcm(noise(20, amplitude: 0.02, seed: 3))),
            ("speech", pcm(speech)),
            ("speechAfter10sSilence", pcm(silence(10) + speech)),
            ("speechAfter10sNoise", pcm(lowNoise10 + speech)),
            ("speechAfter16sSilence", pcm(silence(16) + speech)),
            ("liveRecording", pcm(decoded("live-recorded-inflated-duration.m4a"))),
        ]
    }

    // MARK: Chunk patterns

    private enum Pattern: String, CaseIterable {
        case fixed3200, tap2730, randomEven, randomAny, single
    }

    private static func chunks(_ data: Data, _ pattern: Pattern) -> [Data] {
        var sizes: [Int] = []
        var lcg = LCG(state: 0xC0FFEE)
        var total = 0, toggle = false
        while total < data.count {
            let size: Int
            switch pattern {
            case .fixed3200: size = 3200
            case .tap2730: size = toggle ? 2732 : 2730; toggle.toggle()
            case .randomEven: size = lcg.int(1 ... 4000) * 2
            case .randomAny: size = lcg.int(1 ... 8000)
            case .single: size = data.count
            }
            let clamped = min(size, data.count - total)
            sizes.append(clamped)
            total += clamped
        }
        var result: [Data] = []
        var offset = data.startIndex
        for size in sizes {
            result.append(data.subdata(in: offset ..< offset + size))
            offset += size
        }
        return result
    }

    /// Steps of both gates up to and including the timeout append (or the end of the data).
    private func run(_ data: Data, _ pattern: Pattern, cap: Int) -> (production: [Step], reference: [Step]) {
        let gate = RealtimeSpeechGate(maxBytes: cap)
        let reference = ReferenceGate(maxBytes: cap)
        var production: [Step] = [], expected: [Step] = []
        for chunk in Self.chunks(data, pattern) {
            let released = gate.append(chunk)
            production.append(Step(released: released, timedOut: gate.consumeNoSpeechTimeout()))
            let step = reference.append(chunk)
            expected.append(step)
            if step.timedOut { break }
        }
        return (production, expected)
    }

    // MARK: Tests

    func test_gateMatchesReferenceOnEveryFixtureAndChunking() throws {
        for fixture in try Self.fixtures() {
            for pattern in Pattern.allCases {
                for cap in [PreConnectAudioBuffer.defaultMaxBytes, 64000] {
                    let (production, reference) = run(fixture.data, pattern, cap: cap)
                    XCTAssertEqual(production.count, reference.count)
                    for index in reference.indices where production[index] != reference[index] {
                        XCTFail("\(fixture.name) \(pattern.rawValue) cap \(cap): append \(index) differs")
                        break
                    }
                }
            }
        }
    }

    /// Append index (0-based) where the gate opens and where it reports the timeout, default cap, 3 200-byte chunks.
    /// Numbers recorded on the code before DICT-1.
    func test_goldenOpenIndices() throws {
        let expected: [String: (open: Int?, timeout: Int?)] = Self.golden
        for fixture in try Self.fixtures() {
            let gate = RealtimeSpeechGate()
            var opened: Int?, timedOut: Int?
            for (index, chunk) in Self.chunks(fixture.data, .fixed3200).enumerated() {
                let released = gate.append(chunk)
                if opened == nil, !released.isEmpty { opened = index }
                if gate.consumeNoSpeechTimeout() { timedOut = index }
                if opened != nil || timedOut != nil { break }
            }
            print("GOLDEN \(fixture.name) open=\(opened.map(String.init) ?? "nil") timeout=\(timedOut.map(String.init) ?? "nil")")
            guard let want = expected[fixture.name] else { XCTFail("no golden value for \(fixture.name)"); continue }
            XCTAssertEqual(opened, want.open, fixture.name)
            XCTAssertEqual(timedOut, want.timeout, fixture.name)
        }
    }

    static let golden: [String: (open: Int?, timeout: Int?)] = [
        "liveRecording": (1, nil),
        "loudNoise20s": (1, nil),
        "lowNoise20s": (nil, 150),
        "silence20s": (nil, 150),
        "speech": (1, nil),
        "speechAfter10sNoise": (101, nil),
        "speechAfter10sSilence": (101, nil),
        "speechAfter16sSilence": (nil, 150),
    ]
}
