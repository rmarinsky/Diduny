import AVFoundation
import CryptoKit
@testable import Diduny
import Foundation
import Testing

/// MOD-2 safety net: what `AudioConverter.convertToWhisperFormat(audioData:)` returns today for long and odd
/// inputs, as a sample count and a SHA-256 of the raw Float bytes. Block-wise conversion must match bit for bit.
@Suite(.serialized)
struct AudioConverterGoldenTests {
    struct Golden: Sendable, CustomTestStringConvertible {
        let name: String
        /// nil = today's conversion throws.
        let count: Int?
        let sha256: String?
        var testDescription: String { name }
    }

    /// Recorded on the unchanged converter (commit before MOD-2) on macOS 27.2.1 (build 26B131). The hashes are
    /// checked only on that build (another macOS may resample or decode differently); every OS compares with
    /// `LegacyAudioConverter`, a copy of the unchanged converter.
    static let goldenOSBuild = "26B131"
    static let goldens: [Golden] = [
        Golden(name: "stereo48kFloatWAV", count: 2_879_482, sha256: "5411d4bd6643f2d662934b1c4b1efc8d98e286419ce553f6665acc93f8179d2e"),
        Golden(name: "stereo44kAAC", count: 2_878_525, sha256: "9bdd018060f8fb829a2fe2ff72e1cd98d7c6d45b85db1159937b7f97ce633e95"),
        Golden(name: "mono16kInt16WAV", count: 2_880_000, sha256: "bec596a8933bcc945b17ed2869396f5199f29081488f235777fd90bf12b46b7c"),
        Golden(name: "mono16kFloatWAV", count: 479_232, sha256: "db4b8867e7d85d11a4c350007c3b70c137594059546ecf533698a7eab1ce816e"),
        Golden(name: "speechTTS", count: 32787, sha256: "6fa6fb3bf02d29dc353f8c8fb524afe837f40c8b8f3b86340c99bad55b7caae0"),
        Golden(name: "inflatedDuration", count: 48122, sha256: "43356a5a39f80e11facec656295ddc2a2e4f29fcb7bbfa01a8db5154de011160"),
        Golden(name: "emptyWAV", count: nil, sha256: nil),
        Golden(name: "mono22kInt16OddLength", count: 976_552, sha256: "1c963626107c3aa8d3abcd0661e34d7e76ad1a4b872a7ecb8248a2d25d6c8fd8"),
        Golden(name: "mono44kFloatWAV", count: 479_997, sha256: "2041715cb4b344cedb09d5a033a889758631af2564e5ad01240cf55a558609a4"),
        Golden(name: "stereo48kInt24WAV", count: 959_824, sha256: "d25c2e320854b11afe474140b87abe29b92b022af8302db10bb9065d303a5f1c"),
    ]

    static var isGoldenOS: Bool {
        ProcessInfo.processInfo.operatingSystemVersionString.contains(goldenOSBuild)
    }

    // MARK: Fixtures (deterministic)

    struct LCG {
        var state: UInt64
        mutating func next() -> UInt64 {
            state = state &* 6_364_136_223_846_793_005 &+ 1_442_695_040_888_963_407
            return state
        }

        /// -1 ... 1
        mutating func unit() -> Float { Float(Double(next() >> 11) / Double(1 << 53)) * 2 - 1 }
    }

    static let folder: URL = {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("audio-converter-golden", isDirectory: true)
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }()

    static func committedFixture(_ name: String) -> URL {
        URL(fileURLWithPath: #filePath).deletingLastPathComponent().appendingPathComponent("Fixtures/\(name)")
    }

    /// Tone on the left channel, noise on the right (stereo); tone plus a little noise (mono).
    static func fill(_ buffer: AVAudioPCMBuffer, offset: Int, lcg: inout LCG) {
        let rate = buffer.format.sampleRate
        let channels = Int(buffer.format.channelCount)
        let frames = Int(buffer.frameLength)
        if let data = buffer.floatChannelData {
            for frame in 0 ..< frames {
                let tone = Float(0.4 * sin(2 * .pi * 440 * Double(offset + frame) / rate))
                if channels == 1 {
                    data[0][frame] = tone + 0.05 * lcg.unit()
                } else {
                    data[0][frame] = tone
                    data[1][frame] = 0.3 * lcg.unit()
                }
            }
        } else if let data = buffer.int16ChannelData {
            for frame in 0 ..< frames {
                let tone = 0.4 * sin(2 * .pi * 440 * Double(offset + frame) / rate)
                let value = tone + 0.05 * Double(lcg.unit())
                data[0][frame] = Int16(clamping: Int(value * 32767))
            }
        }
    }

    /// Writes `frames` frames of `processing` audio into a file with `settings`, in 1 s pieces.
    static func write(
        _ name: String, settings: [String: Any], processing: AVAudioFormat, frames: Int
    ) throws -> URL {
        let url = folder.appendingPathComponent(name)
        if FileManager.default.fileExists(atPath: url.path) { return url }
        let partial = url.appendingPathExtension("partial")
        try? FileManager.default.removeItem(at: partial)
        var lcg = LCG(state: 42)
        do {
            let file = try AVAudioFile(
                forWriting: partial, settings: settings,
                commonFormat: processing.commonFormat, interleaved: processing.isInterleaved
            )
            let piece = Int(processing.sampleRate)
            var written = 0
            while written < frames {
                let count = min(piece, frames - written)
                let buffer = try #require(AVAudioPCMBuffer(pcmFormat: processing, frameCapacity: AVAudioFrameCount(count)))
                buffer.frameLength = AVAudioFrameCount(count)
                fill(buffer, offset: written, lcg: &lcg)
                try file.write(from: buffer)
                written += count
            }
        }
        try FileManager.default.moveItem(at: partial, to: url)
        return url
    }

    static func derived(_ name: String, make: (URL) throws -> Void) throws -> URL {
        let url = folder.appendingPathComponent(name)
        if FileManager.default.fileExists(atPath: url.path) { return url }
        let partial = folder.appendingPathComponent("partial-\(UUID().uuidString)-\(name)")
        try make(partial)
        try FileManager.default.moveItem(at: partial, to: url)
        return url
    }

    static func floatFormat(rate: Double, channels: AVAudioChannelCount) throws -> AVAudioFormat {
        try #require(AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: rate, channels: channels, interleaved: false))
    }

    static func int16Format(rate: Double) throws -> AVAudioFormat {
        try #require(AVAudioFormat(commonFormat: .pcmFormatInt16, sampleRate: rate, channels: 1, interleaved: true))
    }

    static func wavSettings(rate: Double, channels: Int, bits: Int, float: Bool) -> [String: Any] {
        [
            AVFormatIDKey: kAudioFormatLinearPCM,
            AVSampleRateKey: rate,
            AVNumberOfChannelsKey: channels,
            AVLinearPCMBitDepthKey: bits,
            AVLinearPCMIsFloatKey: float,
            AVLinearPCMIsBigEndianKey: false,
            AVLinearPCMIsNonInterleaved: false,
        ]
    }

    static func fixtureURL(_ name: String) throws -> URL {
        switch name {
        case "stereo48kFloatWAV":
            return try write(
                "stereo48kFloat.wav", settings: wavSettings(rate: 48000, channels: 2, bits: 32, float: true),
                processing: floatFormat(rate: 48000, channels: 2), frames: 48000 * 180
            )
        case "stereo44kAAC":
            return try write(
                "stereo44kAAC.m4a",
                settings: [
                    AVFormatIDKey: kAudioFormatMPEG4AAC,
                    AVSampleRateKey: 44100,
                    AVNumberOfChannelsKey: 2,
                    AVEncoderBitRateKey: 128_000,
                ],
                processing: floatFormat(rate: 44100, channels: 2), frames: 44100 * 180
            )
        case "mono16kInt16WAV":
            return try write(
                "mono16kInt16.wav", settings: wavSettings(rate: 16000, channels: 1, bits: 16, float: false),
                processing: int16Format(rate: 16000), frames: 16000 * 180
            )
        case "mono16kFloatWAV":
            return try write(
                "mono16kFloat.wav", settings: wavSettings(rate: 16000, channels: 1, bits: 32, float: true),
                processing: floatFormat(rate: 16000, channels: 1), frames: 16000 * 30
            )
        case "speechTTS":
            return committedFixture("speech-tts.m4a")
        case "inflatedDuration":
            return committedFixture("live-recorded-inflated-duration.m4a")
        case "emptyWAV":
            return try write(
                "empty.wav", settings: wavSettings(rate: 16000, channels: 1, bits: 16, float: false),
                processing: int16Format(rate: 16000), frames: 0
            )
        case "mono44kFloatWAV":
            // A mono Float32 WAV is read without a format change; one whole-file read returns a multiple of
            // 1 024 frames (today's converter drops the rest of the last 1 024).
            return try write(
                "mono44kFloat.wav", settings: wavSettings(rate: 44100, channels: 1, bits: 32, float: true),
                processing: floatFormat(rate: 44100, channels: 1), frames: 44100 * 30 + 333
            )
        case "stereo48kInt24WAV":
            return try write(
                "stereo48kInt24.wav", settings: wavSettings(rate: 48000, channels: 2, bits: 24, float: false),
                processing: floatFormat(rate: 48000, channels: 2), frames: 48000 * 60 + 101
            )
        case "mono22kInt16OddLength":
            return try write(
                "mono22kInt16Odd.wav", settings: wavSettings(rate: 22050, channels: 1, bits: 16, float: false),
                processing: int16Format(rate: 22050), frames: 22050 * 61 + 777
            )
        case "truncatedInt16WAV":
            // The header promises 10 s; the data ends at 60 % of the file.
            let full = try write(
                "stereo48kInt16Full.wav", settings: wavSettings(rate: 48000, channels: 2, bits: 16, float: false),
                processing: floatFormat(rate: 48000, channels: 2), frames: 48000 * 10
            )
            return try derived("truncatedInt16.wav") { url in
                let data = try Data(contentsOf: full)
                try data.prefix(data.count * 6 / 10).write(to: url)
            }
        case "mono48kFloat64WAV":
            return try write(
                "mono48kFloat64.wav", settings: wavSettings(rate: 48000, channels: 1, bits: 64, float: true),
                processing: floatFormat(rate: 48000, channels: 1), frames: 48000 * 20 + 55
            )
        case "aacNamedWAV":
            let source = try fixtureURL("stereo44kAAC")
            return try derived("aacNamed.wav") { try FileManager.default.copyItem(at: source, to: $0) }
        case "wavNamedBin":
            let source = try fixtureURL("mono22kInt16OddLength")
            return try derived("wavNamed.bin") { try FileManager.default.copyItem(at: source, to: $0) }
        default:
            throw CocoaError(.fileNoSuchFile)
        }
    }

    static func sha256(_ samples: [Float]) -> String {
        let digest = samples.withUnsafeBytes { SHA256.hash(data: $0) }
        return digest.map { String(format: "%02x", $0) }.joined()
    }

    /// Count and hash of a conversion, or nil when it throws.
    static func result(_ convert: () throws -> [Float]) -> (count: Int, sha256: String)? {
        guard let samples = try? convert() else { return nil }
        return (samples.count, sha256(samples))
    }

    // MARK: Tests

    @Test(arguments: goldens)
    func dataPathMatchesGolden(_ golden: Golden) throws {
        let data = try Data(contentsOf: Self.fixtureURL(golden.name))
        let actual = Self.result { try AudioConverter.convertToWhisperFormat(audioData: data) }
        guard Self.isGoldenOS else { return }
        #expect(actual?.count == golden.count, "\(golden.name) count")
        #expect(actual?.sha256 == golden.sha256, "\(golden.name) sha256")
    }

    /// Any OS: the converter returns exactly what the unchanged converter returns.
    @Test(arguments: goldens)
    func dataPathMatchesLegacyConverter(_ golden: Golden) throws {
        let data = try Data(contentsOf: Self.fixtureURL(golden.name))
        let reference = try? LegacyAudioConverter.convertToWhisperFormat(audioData: data)
        let actual = try? AudioConverter.convertToWhisperFormat(audioData: data)
        #expect(actual?.count == reference?.count, "\(golden.name) count")
        #expect(actual == reference, "\(golden.name) samples")
    }

    /// Inputs checked only against `LegacyAudioConverter` (MOD-2): a header longer than the data, a Float64 file
    /// (converted while read), and files whose extension does not match their bytes.
    static let extraFixtures = ["truncatedInt16WAV", "mono48kFloat64WAV", "aacNamedWAV", "wavNamedBin"]
    static let allFixtures = goldens.map(\.name) + extraFixtures

    /// Reference: today's Data path on the file's bytes; nil when it throws.
    static func reference(_ name: String) throws -> [Float]? {
        try? LegacyAudioConverter.convertToWhisperFormat(audioData: Data(contentsOf: fixtureURL(name)))
    }

    @Test(arguments: allFixtures)
    func samplesFromURLEqualsDataPath(_ name: String) throws {
        let reference = try Self.reference(name)
        let url = try Self.fixtureURL(name)
        let fromURL = try? AudioConverter.samples(from: url)
        let fromData = try? AudioConverter.convertToWhisperFormat(audioData: Data(contentsOf: url))
        #expect(fromURL?.count == reference?.count, "\(name) count")
        #expect(fromURL == reference, "\(name) URL samples")
        #expect(fromData == reference, "\(name) Data samples")
    }

    @Test(arguments: allFixtures)
    func blockSizeDoesNotChangeOutput(_ name: String) throws {
        let reference = try Self.reference(name)
        let url = try Self.fixtureURL(name)
        for blockSeconds in [15, 30, 600.0] {
            let samples = try? AudioConverter.samples(from: url, blockSeconds: blockSeconds)
            #expect(samples?.count == reference?.count, "\(name) count, block \(blockSeconds) s")
            #expect(samples == reference, "\(name) samples, block \(blockSeconds) s")
        }
    }

    /// Blocks shorter than the default: every sample value is the same; only the number of final samples the
    /// converter releases may differ (found in MOD-2; why the default block is 15 s and the last piece ≥ 1 block).
    @Test(arguments: allFixtures)
    func smallBlocksKeepEverySampleValue(_ name: String) throws {
        guard let reference = try Self.reference(name) else { return }
        let url = try Self.fixtureURL(name)
        for blockSeconds in [0.1, 1] {
            let samples = try AudioConverter.samples(from: url, blockSeconds: blockSeconds)
            let common = min(samples.count, reference.count)
            #expect(samples.prefix(common) == reference.prefix(common), "\(name) values, block \(blockSeconds) s")
            #expect(abs(samples.count - reference.count) < 16000, "\(name) count, block \(blockSeconds) s")
        }
    }

    @Test func unreadableFileThrowsConversionFailed() throws {
        let url = Self.folder.appendingPathComponent("not-audio-\(UUID().uuidString).wav")
        try Data(repeating: 7, count: 4096).write(to: url)
        defer { try? FileManager.default.removeItem(at: url) }
        #expect(throws: WhisperError.self) { try AudioConverter.samples(from: url) }
    }

    @Test func noTemporaryLinkIsLeftBehind() throws {
        let url = try Self.fixtureURL("aacNamedWAV")
        _ = try AudioConverter.samples(from: url)
        let temp = FileManager.default.temporaryDirectory
        let links = try FileManager.default.contentsOfDirectory(atPath: temp.path).filter { name in
            let destination = try? FileManager.default.destinationOfSymbolicLink(atPath: temp.appendingPathComponent(name).path)
            return destination == url.path
        }
        #expect(links.isEmpty)
    }

    /// Two conversions of the same bytes give the same samples (AAC decode is deterministic on this OS).
    @Test func conversionIsDeterministic() throws {
        let data = try Data(contentsOf: Self.fixtureURL("stereo44kAAC"))
        let first = try AudioConverter.convertToWhisperFormat(audioData: data)
        let second = try AudioConverter.convertToWhisperFormat(audioData: data)
        #expect(first == second)
    }
}

/// Copy of `AudioConverter.convertToWhisperFormat(audioData:)` before MOD-2 (whole file in one buffer, one
/// `convert` call): the reference for the block-wise converter on any OS.
enum LegacyAudioConverter {
    static func convertToWhisperFormat(audioData: Data) throws -> [Float] {
        let tempURL = FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString)
            .appendingPathExtension(detectedAudioFileExtension(for: audioData))
        defer { try? FileManager.default.removeItem(at: tempURL) }
        try audioData.write(to: tempURL)
        return try convert(url: tempURL)
    }

    static func convert(url: URL) throws -> [Float] {
        let sourceFile: AVAudioFile
        do {
            sourceFile = try AVAudioFile(forReading: url)
        } catch {
            throw WhisperError.audioConversionFailed
        }
        let sourceFormat = sourceFile.processingFormat
        let sourceFrameCount = AVAudioFrameCount(sourceFile.length)
        guard let targetFormat = AVAudioFormat(
            commonFormat: .pcmFormatFloat32, sampleRate: 16000, channels: 1, interleaved: false
        ) else {
            throw WhisperError.audioConversionFailed
        }
        if sourceFormat.sampleRate == 16000, sourceFormat.channelCount == 1, sourceFormat.commonFormat == .pcmFormatFloat32 {
            guard let buffer = AVAudioPCMBuffer(pcmFormat: sourceFormat, frameCapacity: sourceFrameCount) else {
                throw WhisperError.audioConversionFailed
            }
            try sourceFile.read(into: buffer)
            return floats(buffer)
        }
        guard let converter = AVAudioConverter(from: sourceFormat, to: targetFormat) else {
            throw WhisperError.audioConversionFailed
        }
        converter.downmix = true
        let ratio = 16000 / sourceFormat.sampleRate
        let outputFrameCount = AVAudioFrameCount(ceil(Double(sourceFrameCount) * ratio))
        guard let outputBuffer = AVAudioPCMBuffer(pcmFormat: targetFormat, frameCapacity: outputFrameCount),
              let sourceBuffer = AVAudioPCMBuffer(pcmFormat: sourceFormat, frameCapacity: sourceFrameCount)
        else {
            throw WhisperError.audioConversionFailed
        }
        try sourceFile.read(into: sourceBuffer)
        var error: NSError?
        var allConsumed = false
        converter.convert(to: outputBuffer, error: &error) { _, outStatus in
            if allConsumed {
                outStatus.pointee = .noDataNow
                return nil
            }
            allConsumed = true
            outStatus.pointee = .haveData
            return sourceBuffer
        }
        if error != nil { throw WhisperError.audioConversionFailed }
        return floats(outputBuffer)
    }

    private static func floats(_ buffer: AVAudioPCMBuffer) -> [Float] {
        guard let channelData = buffer.floatChannelData else { return [] }
        return Array(UnsafeBufferPointer(start: channelData[0], count: Int(buffer.frameLength)))
    }

    private static func detectedAudioFileExtension(for audioData: Data) -> String {
        guard audioData.count >= 12 else { return "wav" }
        let bytes = [UInt8](audioData.prefix(12))
        if bytes[0] == 0x52, bytes[1] == 0x49, bytes[2] == 0x46, bytes[3] == 0x46,
           bytes[8] == 0x57, bytes[9] == 0x41, bytes[10] == 0x56, bytes[11] == 0x45 { return "wav" }
        if bytes[0] == 0x66, bytes[1] == 0x4C, bytes[2] == 0x61, bytes[3] == 0x43 { return "flac" }
        if bytes[4] == 0x66, bytes[5] == 0x74, bytes[6] == 0x79, bytes[7] == 0x70 { return "m4a" }
        if (bytes[0] == 0x49 && bytes[1] == 0x44 && bytes[2] == 0x33) || (bytes[0] == 0xFF && (bytes[1] & 0xE0) == 0xE0) {
            return "mp3"
        }
        if bytes[0] == 0x4F, bytes[1] == 0x67, bytes[2] == 0x67, bytes[3] == 0x53 { return "ogg" }
        return "wav"
    }
}
